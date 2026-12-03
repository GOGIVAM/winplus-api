using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Backend.Services;
using Backend.Models.Entities;
using Backend.Models.DTOs;
using Backend.Extensions;
using System.Text.RegularExpressions;

namespace Backend.Controllers;

/// <summary>
/// Shopping cart management controller
/// GET endpoints are public (anonymous cart), others require authentication
///
/// Prix affiché (défaut annexe de la décision 10.2) : chaque ligne porte le
/// prix stocké au panier (CartItem.Price, relu en base à l'ajout), et non le
/// prix courant du contenu. C'est ce prix que OrderService.PriceUserCartAsync
/// compare au prix serveur pour produire les PriceAdjustments. Afficher le
/// prix courant faisait intégrer l'écart au sous-total affiché, puis le
/// client l'ajoutait une seconde fois à partir des PriceAdjustments. Le
/// montant finalement dû reste celui de la commande créée (Order.TotalAmount).
///
/// TVA : même règle que la commande (<see cref="VatPolicy"/>) : lot 9.7b (18.21),
/// prix TTC saisis ; Subtotal = Total = somme des prix TTC, Tax = TVA incluse.
/// </summary>
[ApiController]
[Route("api/cart")]
public class CartController : ControllerBase
{
    private readonly ICartService _cartService;
    private readonly ILogger<CartController> _logger;
    private readonly IPromoCodeService _promoCodeService;

    public CartController(
        ICartService cartService,
        ILogger<CartController> logger,
        IPromoCodeService promoCodeService)
    {
        _cartService = cartService;
        _logger = logger;
        _promoCodeService = promoCodeService;
    }

    /// <summary>
    /// B1 (achat de formation) : un CartItem porte soit un Subject soit un
    /// Course (xor, voir CartItem.cs). Un seul point de conversion vers le
    /// DTO plutôt que de dupliquer le branchement Subject/Course dans
    /// chacun des quatre endpoints qui le construisaient avant ce correctif.
    /// </summary>
    private static CartItemDto ToDto(CartItem item) => new CartItemDto
    {
        Id = item.Id,
        SubjectId = item.SubjectId,
        CourseId = item.CourseId,
        Title = item.CourseId != null
            ? (!string.IsNullOrWhiteSpace(item.Course?.Title) ? item.Course!.Title : $"Formation #{item.CourseId}")
            : (!string.IsNullOrWhiteSpace(item.Subject?.Title) ? item.Subject!.Title : $"Article #{item.SubjectId}"),
        Description = item.CourseId != null ? item.Course?.Description : item.Subject?.Description,
        Price = item.Price,
        Image = item.CourseId != null ? item.Course?.ThumbnailUrl : item.Subject?.ThumbnailUrl,
        Quantity = 1,
        AddedAt = item.AddedAt,
    };

    [HttpGet]
    [ProducesResponseType(typeof(CartResponseDto), 200)]
    [ProducesResponseType(401)]
    [ProducesResponseType(500)]
    public async Task<IActionResult> GetCart([FromQuery] string? deviceId = null)
    {
        try
        {
            // 🔍 DEBUG: Afficher le token reçu et tous les claims disponibles
            var authHeader = Request.Headers.Authorization.ToString();
            var allClaims = string.Join(", ", User.Claims.Select(c => $"{c.Type}={c.Value}"));
            var rawToken = authHeader.StartsWith("Bearer ") ? authHeader.Substring(7) : "(NO BEARER PREFIX)";
            
            _logger.LogInformation(
                "[GetCart] 🔍 DEBUG - Requête panier reçue\n" +
                "DeviceId: {DeviceId}\n" +
                "Token Length: {TokenLength}\n" +
                "User.Identity.IsAuthenticated: {IsAuthenticated}\n" +
                "Timestamp: {Timestamp}",
                deviceId ?? "(NO DEVICE ID)",
                rawToken.Length,
                User.Identity?.IsAuthenticated ?? false,
                DateTime.UtcNow
            );
            
            // ✅ Optionnel: vérifier si l'utilisateur est authentifié
            int? userId = null;
            if (User.Identity?.IsAuthenticated ?? false)
            {
                // ✅ Utilisateur authentifié - récupérer son userId
                try
                {
                    userId = User.GetUserId();
                    var userEmail = User.FindFirst(System.Security.Claims.ClaimTypes.Email)?.Value;
                    var userRole = User.FindFirst(System.Security.Claims.ClaimTypes.Role)?.Value;
                    
                    _logger.LogInformation(
                        "[GetCart] 🛒 Authenticated user cart request\n" +
                        "UserId: {UserId}\n" +
                        "Email: {Email}\n" +
                        "Timestamp: {Timestamp}",
                        userId,
                        userEmail,
                        DateTime.UtcNow
                    );
                }
                catch (UnauthorizedAccessException ex)
                {
                    _logger.LogWarning(ex, "[GetCart] ❌ Failed to extract userId from token");
                    return Unauthorized(new 
                    { 
                        error = "Invalid token", 
                        details = ex.Message 
                    });
                }
            }
            else
            {
                // ✅ Utilisateur anonyme - pas authentifié
                _logger.LogInformation(
                    "[GetCart] 🛒 Anonymous cart request with deviceId: {DeviceId}\n" +
                    "Timestamp: {Timestamp}",
                    deviceId ?? "(NO DEVICE ID)",
                    DateTime.UtcNow
                );
            }

            // ✅ Récupérer les items du panier (différent selon auth)
            IEnumerable<CartItem> items;
            
            if (userId.HasValue && userId > 0)
            {
                // Panier authentifié: récupérer de la BD
                items = await _cartService.GetUserCartAsync(userId.Value);
                
                // ✅ DEBUG: Vérifier si les Subjects sont chargés
                var itemsWithMissingSubjects = items.Where(i => i.Subject == null).ToList();
                if (itemsWithMissingSubjects.Any())
                {
                    _logger.LogWarning(
                        "[GetCart] ⚠️ Found {Count} items without Subject data - requires Include in query",
                        itemsWithMissingSubjects.Count
                    );
                }
            }
            else if (!string.IsNullOrEmpty(deviceId))
            {
                // ✅ Panier anonyme: persisté en base par deviceId (survit à un
                // redémarrage du service, contrairement à l'ancien stockage en mémoire)
                items = await _cartService.GetAnonymousCartAsync(deviceId);
                _logger.LogInformation(
                    "[GetCart] ✅ Panier anonyme récupéré\n" +
                    "DeviceId: {DeviceId}\n" +
                    "ItemCount: {ItemCount}\n" +
                    "Timestamp: {Timestamp}",
                    deviceId,
                    items.Count(),
                    DateTime.UtcNow
                );
            }
            else
            {
                // Pas d'utilisateur, pas de deviceId: retourner panier vide
                items = new List<CartItem>();
                _logger.LogWarning(
                    "[GetCart] ⚠️ No userId and no deviceId provided - returning empty cart"
                );
            }

            // ✅ Convertir en DTO avec la structure complète du panier
            // ✅ CORRECTION: Validation STRICTE et enrichissement des données d'items
            var validatedItems = items
                .Where(item =>
                {
                    // B1 (achat de formation) : une ligne valide porte SOIT un
                    // SubjectId SOIT un CourseId (jamais aucun des deux, la
                    // contrainte xor est posée en base  voir SQL_AddCourseCheckout.sql).
                    if ((item.SubjectId == null || item.SubjectId <= 0) && (item.CourseId == null || item.CourseId <= 0))
                    {
                        _logger.LogWarning("[GetCart] ⚠️ CartItem {CartItemId} has neither a valid SubjectId nor CourseId", item.Id);
                        return false;
                    }
                    if (item.Subject == null && item.Course == null)
                        _logger.LogWarning("[GetCart] ⚠️ CartItem {CartItemId} content still null after load  keeping with stored price", item.Id);
                    return true;
                })
                .Select(ToDto)
                .ToList();
            
            // ✅ Log les items filtrés (invalides)
            var invalidItemsCount = items.Count() - validatedItems.Count;
            if (invalidItemsCount > 0)
            {
                _logger.LogWarning(
                    "[GetCart] ⚠️ Filtered out {InvalidCount} invalid cart items",
                    invalidItemsCount
                );
            }
            
            var cartDto = new CartResponseDto
            {
                Items = validatedItems,
                ItemsCount = validatedItems.Count,
                Subtotal = validatedItems.Sum(i => i.Price),
                Discount = 0,
                // Lot 9.7b (18.21) : prix TTC saisis ; Tax = TVA incluse (informative), Total = somme des prix.
                Tax = validatedItems.Sum(i => VatPolicy.TaxIncludedIn(i.Price)),
                Total = validatedItems.Sum(i => i.Price),
                Currency = "XAF",
                UpdatedAt = DateTime.UtcNow
            };
            
            // ✅ Log adapté: distinguer panier anonyme vs panier utilisateur
            if (!userId.HasValue || userId == 0)
            {
                _logger.LogInformation(
                    "[GetCart] ✅ Anonymous cart retrieved (empty - expected)\n" +
                    "UserStatus: {UserStatus}\n" +
                    "ItemCount: {ItemCount}\n" +
                    "Note: {Note}\n" +
                    "IP: {IpAddress}\n" +
                    "Timestamp: {Timestamp}",
                    "Anonymous",
                    cartDto.ItemsCount,
                    "Frontend manages localStorage for anonymous users",
                    HttpContext.Connection.RemoteIpAddress,
                    DateTime.UtcNow
                );
            }
            else
            {
                _logger.LogInformation(
                    "[GetCart] ✅ Authenticated user cart retrieved\n" +
                    "UserId: {UserId}\n" +
                    "ItemCount: {ItemCount}\n" +
                    "Total: {Total} XAF\n" +
                    "Timestamp: {Timestamp}",
                    userId,
                    cartDto.ItemsCount,
                    cartDto.Total,
                    DateTime.UtcNow
                );
            }
            return Ok(cartDto);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "[GetCart] ❌ Erreur lors de la récupération du panier\n" +
                "Exception: {ExceptionMessage}\n" +
                "StackTrace: {StackTrace}\n" +
                "Timestamp: {Timestamp}",
                ex.Message,
                ex.StackTrace,
                DateTime.UtcNow
            );
            return StatusCode(500, new 
            { 
                error = "Server error", 
                details = ex.Message 
            });
        }
    }

    /// <summary>
    /// Add item to shopping cart
    /// </summary>
    [HttpPost("items")]
    // ✅ REMOVED [Authorize] - Allow anonymous carts with deviceId
    [ProducesResponseType(typeof(CartResponseDto), 200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(500)]
    public async Task<IActionResult> AddToCart([FromBody] AddToCartRequestDto request)
    {
        try
        {
            // Validation
            if (request == null)
            {
                return BadRequest(new { error = "Request body is required" });
            }

            // B1 (achat de formation) : exactement l'un des deux doit être
            // fourni. CourseId prime si les deux le sont par erreur côté
            // client  jamais les deux traités comme deux lignes.
            bool isCoursePurchase = request.CourseId.HasValue && request.CourseId.Value > 0;
            if (!isCoursePurchase && request.SubjectId <= 0)
            {
                return BadRequest(new { error = "Invalid subject ID" });
            }

            // Module 17 : le prix transmis par le client est explicitement
            // ignoré  il est relu en base par le service. Le champ est
            // conservé dans le DTO pour ne pas casser les clients web et
            // mobile déjà déployés qui l'envoient encore.

            // ✅ Handle both authenticated users and anonymous users
            int userId = 0;
            bool isAuthenticated = false;
            
            // Check if user is authenticated
            if (User.Identity?.IsAuthenticated == true)
            {
                try
                {
                    userId = User.GetUserId();
                    isAuthenticated = true;
                    _logger.LogInformation("[AddToCart] Authenticated user {UserId} adding item: SubjectId={SubjectId}", 
                        userId, request.SubjectId);
                }
                catch (UnauthorizedAccessException ex)
                {
                    _logger.LogWarning(ex, "[AddToCart] Authenticated user with invalid token");
                }
            }
            else if (!string.IsNullOrEmpty(request.DeviceId))
            {
                // Anonymous user with deviceId
                _logger.LogInformation("[AddToCart] Anonymous user {DeviceId} adding item: SubjectId={SubjectId}", 
                    request.DeviceId, request.SubjectId);
                // For anonymous users, we could use a hash of deviceId as negative userId
                // But for now, we'll return the item directly without storing in DB
                userId = 0; // Indicates anonymous
            }
            else
            {
                return BadRequest(new { error = "Authentication required or DeviceId must be provided" });
            }
            
            // ✅ For authenticated users, save to DB. For anonymous, add to in-memory service.
            // Both paths return CartResponseDto (unified format  audit section 8.4 ✅)
            if (isAuthenticated && userId > 0)
            {
                var added = isCoursePurchase
                    ? await _cartService.AddCourseToCartAsync(userId, request.CourseId!.Value)
                    : await _cartService.AddToCartAsync(userId, request.SubjectId);
                if (added == null)
                {
                    return BadRequest(new { error = "Failed to add item to cart" });
                }

                var updatedItems = (await _cartService.GetUserCartAsync(userId))
                    .Select(ToDto).ToList();

                var cartResponse = new CartResponseDto
                {
                    Items = updatedItems,
                    ItemsCount = updatedItems.Count,
                    Subtotal = updatedItems.Sum(i => i.Price),
                    Discount = 0,
                    Tax = updatedItems.Sum(i => VatPolicy.TaxIncludedIn(i.Price)),
                    Total = updatedItems.Sum(i => i.Price),
                    Currency = "XAF",
                    UpdatedAt = DateTime.UtcNow
                };

                _logger.LogInformation("[AddToCart] ✅ Full cart returned for user {UserId}: {ItemCount} items, {Total} XAF",
                    userId, cartResponse.ItemsCount, cartResponse.Total);
                return Ok(cartResponse);
            }
            else if (!string.IsNullOrEmpty(request.DeviceId))
            {
                // ✅ Anonymous user: persisté en base par deviceId (survit à un
                // redémarrage du service  voir CartItem.cs)
                if (isCoursePurchase)
                    await _cartService.AddCourseToAnonymousCartAsync(request.DeviceId, request.CourseId!.Value);
                else
                    await _cartService.AddToAnonymousCartAsync(request.DeviceId, request.SubjectId);

                var anonymousList = await _cartService.GetAnonymousCartAsync(request.DeviceId);
                var anonymousItems = anonymousList.Select(ToDto).ToList();

                var cartResponse = new CartResponseDto
                {
                    Items = anonymousItems,
                    ItemsCount = anonymousItems.Count,
                    Subtotal = anonymousItems.Sum(i => i.Price),
                    Discount = 0,
                    Tax = anonymousItems.Sum(i => VatPolicy.TaxIncludedIn(i.Price)),
                    Total = anonymousItems.Sum(i => i.Price),
                    Currency = "XAF",
                    UpdatedAt = DateTime.UtcNow
                };

                _logger.LogInformation("[AddToCart] ✅ Full anonymous cart returned for {DeviceId}: {ItemCount} items",
                    request.DeviceId, cartResponse.ItemsCount);
                return Ok(cartResponse);
            }
            else
            {
                return BadRequest(new { error = "Invalid request: no userId or deviceId" });
            }
        }
        // Épreuve déjà possédée : 409 lisible par le client (fenêtre « déjà à toi »).
        catch (SubjectAlreadyOwnedException ex)
        {
            return Conflict(new { code = "already_owned", error = ex.Message, subjectId = ex.SubjectId });
        }
        // Lot 9.7b (F3, F10) : formation déjà achetée, déjà suivie, à soi ou gratuite.
        catch (CoursePurchaseRefusedException ex)
        {
            return Conflict(new { code = ex.Code, error = ex.Message, courseId = ex.CourseId });
        }
        // Robustesse (03/12/2026) : entrée invalide (épreuve/formation/utilisateur introuvable ou
        // non publié, levé par CartService) -> 400 au lieu de 500. Placé APRÈS les catches spécifiques
        // (SubjectAlreadyOwned/CoursePurchaseRefused héritent d'InvalidOperationException) et AVANT le
        // catch générique. Messages du service anodins (pas de plomberie).
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning(ex, "Ajout au panier refusé (entrée invalide)");
            return BadRequest(new { error = ex.Message });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error adding item to cart");
            return StatusCode(500, new
            {
                error = "Server error",
                details = ex.Message
            });
        }
    }

    /// <summary>
    /// Remove item from shopping cart
    /// Supports both authenticated users and anonymous users with deviceId
    /// </summary>
    [HttpDelete("items/{id}")]
    // ✅ REMOVED [Authorize] - Support anonymous carts with deviceId
    [ProducesResponseType(204)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(404)]
    [ProducesResponseType(500)]
    public async Task<IActionResult> RemoveFromCart(string id, [FromQuery] string? deviceId = null)
    {
        try
        {
            // ✅ Parse parameter: can be either CartItemId (int) for authenticated or SubjectId for anonymous
            int subjectOrItemId;
            
            if (!int.TryParse(id, out subjectOrItemId))
            {
                // Not a pure integer, try to extract from format "cart_..._subjectId"
                var match = System.Text.RegularExpressions.Regex.Match(id, @"_(\d+)$");
                if (match.Success && int.TryParse(match.Groups[1].Value, out var extractedId))
                {
                    subjectOrItemId = extractedId;
                }
                else
                {
                    return BadRequest(new { error = "Invalid item ID format" });
                }
            }

            // ✅ Check if user is authenticated
            int userId = 0;
            bool isAuthenticated = false;
            
            if (User.Identity?.IsAuthenticated == true)
            {
                try
                {
                    userId = User.GetUserId();
                    isAuthenticated = true;
                    _logger.LogInformation("[@RemoveFromCart] Removing cart item {CartItemId} for user {UserId}", subjectOrItemId, userId);
                }
                catch (UnauthorizedAccessException ex)
                {
                    _logger.LogWarning(ex, "[RemoveFromCart] Unauthorized remove from cart attempt");
                    return Unauthorized(new { error = "Invalid token" });
                }
                
                var result = await _cartService.RemoveFromCartAsync(userId, subjectOrItemId);
                
                if (!result)
                {
                    _logger.LogWarning("[RemoveFromCart] Cart item {CartItemId} not found for user {UserId}", subjectOrItemId, userId);
                    return NotFound(new { error = "Cart item not found" });
                }

                _logger.LogInformation("[RemoveFromCart] Cart item {CartItemId} removed for user {UserId}", subjectOrItemId, userId);
                return NoContent();
            }
            else if (!string.IsNullOrEmpty(deviceId))
            {
                // ✅ Anonymous user: remove from anonymous cart using SubjectId
                var result = await _cartService.RemoveFromAnonymousCartAsync(deviceId, subjectOrItemId);
                
                if (!result)
                {
                    _logger.LogWarning("[RemoveFromCart] Cart item {SubjectId} not found for anonymous {DeviceId}", subjectOrItemId, deviceId);
                    return NotFound(new { error = "Cart item not found" });
                }

                _logger.LogInformation("[RemoveFromCart] Cart item {SubjectId} removed for anonymous {DeviceId}", subjectOrItemId, deviceId);
                return NoContent();
            }
            else
            {
                return BadRequest(new { error = "Authentication required or DeviceId must be provided" });
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[RemoveFromCart] Error removing item from cart: CartItemId={CartItemId}", id);
            return StatusCode(500, new 
            { 
                error = "Server error", 
                details = ex.Message 
            });
        }
    }
    /// <summary>
    /// B1 (achat de formation) : retrait d'une formation du panier. Endpoint
    /// dédié plutôt qu'une branche supplémentaire dans RemoveFromCart
    /// ci-dessus, dont le paramètre `id` jongle déjà entre CartItemId et
    /// SubjectId selon son format  y ajouter une troisième signification
    /// (CourseId) aurait rendu cette ambiguïté existante encore plus fragile.
    /// </summary>
    [HttpDelete("items/course/{courseId}")]
    [ProducesResponseType(204)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(404)]
    [ProducesResponseType(500)]
    public async Task<IActionResult> RemoveCourseFromCart(int courseId, [FromQuery] string? deviceId = null)
    {
        try
        {
            if (User.Identity?.IsAuthenticated == true)
            {
                int userId;
                try
                {
                    userId = User.GetUserId();
                }
                catch (UnauthorizedAccessException)
                {
                    return Unauthorized(new { error = "Invalid token" });
                }

                var result = await _cartService.RemoveCourseFromCartAsync(userId, courseId);
                if (!result)
                    return NotFound(new { error = "Cart item not found" });

                return NoContent();
            }
            else if (!string.IsNullOrEmpty(deviceId))
            {
                var result = await _cartService.RemoveCourseFromAnonymousCartAsync(deviceId, courseId);
                if (!result)
                    return NotFound(new { error = "Cart item not found" });

                return NoContent();
            }

            return BadRequest(new { error = "Authentication required or DeviceId must be provided" });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[RemoveCourseFromCart] Error removing course {CourseId} from cart", courseId);
            return StatusCode(500, new { error = "Server error", details = ex.Message });
        }
    }

    /// <summary>
    /// Clear all items from shopping cart
    /// Supports both authenticated users and anonymous users with deviceId
    /// </summary>
    [HttpDelete]
    // ✅ REMOVED [Authorize] - Support anonymous carts with deviceId
    [ProducesResponseType(200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(500)]
    public async Task<IActionResult> ClearCart([FromQuery] string? deviceId = null)
    {
        try
        {
            // ✅ Check if user is authenticated
            int userId = 0;
            bool isAuthenticated = false;
            
            if (User.Identity?.IsAuthenticated == true)
            {
                try
                {
                    userId = User.GetUserId();
                    isAuthenticated = true;
                    _logger.LogInformation("[ClearCart] Clearing cart for user {UserId}", userId);
                }
                catch (UnauthorizedAccessException ex)
                {
                    _logger.LogWarning(ex, "[ClearCart] Unauthorized clear cart attempt");
                    return Unauthorized(new { error = "Invalid token" });
                }
                
                var result = await _cartService.ClearCartAsync(userId);

                _logger.LogInformation("[ClearCart] Cart cleared for user {UserId}", userId);
                
                return Ok(new 
                { 
                    success = true, 
                    message = "Cart cleared successfully" 
                });
            }
            else if (!string.IsNullOrEmpty(deviceId))
            {
                // ✅ Anonymous user: clear anonymous cart
                await _cartService.ClearAnonymousCartAsync(deviceId);

                _logger.LogInformation("[ClearCart] Cart cleared for anonymous {DeviceId}", deviceId);
                
                return Ok(new 
                { 
                    success = true, 
                    message = "Cart cleared successfully" 
                });
            }
            else
            {
                return BadRequest(new { error = "Authentication required or DeviceId must be provided" });
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[ClearCart] Error clearing cart");
            return StatusCode(500, new 
            { 
                error = "Server error", 
                details = ex.Message 
            });
        }
    }

    /// <summary>
    /// Apply promo code to cart
    /// </summary>
    [HttpPost("promo")]
    // ✅ REMOVED [Authorize] - Allow anonymous users to apply promo codes
    [ProducesResponseType(200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(500)]
    public async Task<IActionResult> ApplyPromoCode([FromBody] ApplyPromoCodeDto request)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(request?.Code))
            {
                return BadRequest(new { error = "Promo code is required" });
            }
            // Robustesse (03/12/2026) : rejeter les caractères de contrôle (dont l'octet nul \u0000,
            // invalide en UTF-8 Postgres -> 22021 -> 500) et un code démesuré, AVANT toute requête.
            if (request.Code.Length > 64 || request.Code.Any(char.IsControl))
            {
                return BadRequest(new { error = "Code promo introuvable." });
            }

            int userId = User.GetUserId();
            _logger.LogInformation("Applying promo code '{Code}' for user {UserId}", request.Code, userId);

            var cartItems = (await _cartService.GetUserCartAsync(userId)).ToList();
            var cartTotal = cartItems.Sum(i => i.Price);
            // Lot 9.7b (F9) : les formations du panier sont éligibles aux codes
            // « courses » (moteur de promotion unifié) ; même calcul qu'à la
            // création de la commande. Indicatif : la commande recalcule.
            var subjectIds = cartItems.Where(i => i.SubjectId != null).Select(i => i.SubjectId!.Value).ToList();

            var result = await _promoCodeService.ValidatePromoCodeAsync(userId, new ValidatePromoCodeRequest
            {
                Code       = request.Code,
                CartTotal  = cartTotal > 0 ? cartTotal : 1m, // évite la validation [Range(0.01,...)]
                SubjectIds = subjectIds,
                CatalogTotal = cartItems.Where(i => i.SubjectId != null).Sum(i => i.Price),
                CourseIds = cartItems.Where(i => i.CourseId != null).Select(i => i.CourseId!.Value).ToList(),
                CoursesTotal = cartItems.Where(i => i.CourseId != null).Sum(i => i.Price),
            });

            if (!result.IsValid)
                return BadRequest(new { success = false, error = result.ErrorMessage });

            return Ok(new
            {
                success     = true,
                message     = "Code promo appliqué avec succès",
                discount    = result.DiscountAmount,
                finalAmount = result.FinalAmount,
                data        = result
            });
        }
        catch (UnauthorizedAccessException ex)
        {
            return Unauthorized(new { error = "Invalid token" });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error applying promo code");
            return StatusCode(500, new { error = "Server error" });
        }
    }

    /// <summary>
    /// Remove promo code from cart
    /// </summary>
    [HttpDelete("promo")]
    // ✅ REMOVED [Authorize] - Allow anonymous users to remove promo codes
    [ProducesResponseType(200)]
    [ProducesResponseType(401)]
    [ProducesResponseType(500)]
    public async Task<IActionResult> RemovePromoCode()
    {
        try
        {
            int userId = User.GetUserId();
            _logger.LogInformation("Removing promo code for user {UserId}", userId);

            // Les codes promo sont appliqués à la commande, pas stockés dans le panier.
            // Supprimer côté client suffit ; aucune entrée BDD à effacer à ce stade.
            return Ok(new
            {
                success = true,
                message = "Code promo retiré du panier"
            });
        }
        catch (UnauthorizedAccessException ex)
        {
            return Unauthorized(new { error = "Invalid token" });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error removing promo code");
            return StatusCode(500, new { error = "Server error" });
        }
    }

    /// <summary>
    /// Sync local cart with server (for offline/online sync)
    /// </summary>
    [HttpPost("sync")]
    // ✅ REMOVED [Authorize] - Allow anonymous users to sync their carts
    [ProducesResponseType(typeof(CartResponseDto), 200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(500)]
    public async Task<IActionResult> SyncCart([FromBody] CartResponseDto localCart)
    {
        try
        {
            if (localCart == null)
            {
                return BadRequest(new { error = "Cart data is required" });
            }

            int userId = User.GetUserId();
            _logger.LogInformation("Syncing cart for user {UserId}: {ItemCount} items", 
                userId, localCart.Items.Count);

            // Fusion : on ajoute les items locaux absents du panier serveur
            var serverItems = (await _cartService.GetUserCartAsync(userId)).ToList();
            var serverSubjectIds = serverItems.Where(i => i.SubjectId != null).Select(i => i.SubjectId!.Value).ToHashSet();
            var serverCourseIds = serverItems.Where(i => i.CourseId != null).Select(i => i.CourseId!.Value).ToHashSet();

            foreach (var localItem in localCart.Items.Where(i => i.SubjectId != null && !serverSubjectIds.Contains(i.SubjectId.Value)))
            {
                try
                {
                    await _cartService.AddToCartAsync(userId, localItem.SubjectId!.Value);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning("Sync: impossible d'ajouter le sujet {SubjectId}: {Err}", localItem.SubjectId, ex.Message);
                }
            }

            // B1 (achat de formation) : même fusion pour les formations.
            foreach (var localItem in localCart.Items.Where(i => i.CourseId != null && !serverCourseIds.Contains(i.CourseId.Value)))
            {
                try
                {
                    await _cartService.AddCourseToCartAsync(userId, localItem.CourseId!.Value);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning("Sync: impossible d'ajouter la formation {CourseId}: {Err}", localItem.CourseId, ex.Message);
                }
            }

            serverItems = (await _cartService.GetUserCartAsync(userId)).ToList();

            var cartDto = new CartResponseDto
            {
                Items = serverItems.Select(ToDto).ToList(),
                ItemsCount = serverItems.Count,
                Subtotal = serverItems.Sum(i => i.Price),
                Discount = 0,
                Tax = serverItems.Sum(i => VatPolicy.TaxIncludedIn(i.Price)),
                Total = serverItems.Sum(i => i.Price),
                Currency = "XAF",
                UpdatedAt = DateTime.UtcNow
            };

            return Ok(cartDto);
        }
        catch (UnauthorizedAccessException ex)
        {
            return Unauthorized(new { error = "Invalid token" });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error syncing cart");
            return StatusCode(500, new { error = "Server error" });
        }
    }
}