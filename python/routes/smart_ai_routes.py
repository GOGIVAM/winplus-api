"""
WinAI Smart Routes  Fonctionnalités IA cross-comptes
  POST /api/ai/generate-notification    notification personnalisée DeepSeek
  POST /api/ai/summarize-notifications  résumé bullet-points des notifications non lues
  POST /api/ai/content-fit-analysis    analyse d'adéquation contenu/profil utilisateur
"""

from fastapi import APIRouter, HTTPException, status, Depends, Request
from pydantic import BaseModel
from typing import Optional, List, Dict, Any
import logging
import time
from datetime import datetime, timedelta

from services.deepseek_client import get_deepseek_client
from services.language import in_language, language_directive, is_english
from services.prompt_builder import _VARK_INSTRUCTIONS
from auth import verify_token, require_user_or_service, UserTokenData
from database import Database, User, QuizAttempt, DailyScore, Subject, DownloadHistory, Goal, QuizMistake, ChatbotContext, Enrollment

logger = logging.getLogger(__name__)

smart_ai_router = APIRouter(tags=["smart-ai"])

# ─── In-memory cache & rate-limit (TTL 24h, max 3 notifs/user/jour) ─────────

_notif_cache: Dict[tuple, tuple[float, dict]] = {}   # (user_id, type, hash) → (ts, result)
_notif_daily: Dict[int, tuple[int, str]] = {}         # user_id → (count, date_str)

_CACHE_TTL  = 86_400   # 24 h en secondes
_RATE_LIMIT = 3        # max notifications personnalisées par user par jour


def _load_student_generation_signals(user_id: int) -> tuple[str, list[str]]:
    """
    Module 16 (lot 6)  Signaux de profil supplémentaires pour les
    générateurs de contenu de quiz et de révision, qui n'exploitaient déjà
    les lacunes/objectifs/bulletins mais ignoraient le style d'apprentissage
    et les matières réellement inscrites.

    Retourne (style_instruction, enrolled_subjects) :
    - style_instruction : bloc d'instructions VARK réutilisé TEL QUEL depuis
      prompt_builder._VARK_INSTRUCTIONS (chat)  ne duplique jamais ce texte,
      conformément à l'audit. Chaîne vide si style non renseigné (repli
      identique au comportement précédent, cas "élève sans style").
    - enrolled_subjects : matières réellement inscrites (max 6), jamais
      utilisées jusqu'ici comme signal de génération.
    """
    db = Database()
    session = db.SessionLocal()
    try:
        style = (
            session.query(ChatbotContext.LearningStyle)
            .filter(ChatbotContext.UserId == user_id)
            .scalar()
        )
        style_instruction = _VARK_INSTRUCTIONS.get(style, "") if style else ""

        subjects = [
            title for (title,) in
            session.query(Subject.Title)
            .join(Enrollment, Enrollment.SubjectId == Subject.Id)
            .filter(Enrollment.UserId == user_id, Enrollment.IsDeleted == False)
            .limit(6)
            .all()
        ]
        return style_instruction, subjects
    except Exception as e:
        logger.warning(f"[generation-signals] could not load signals for user {user_id}: {e}")
        return "", []
    finally:
        session.close()


def _rate_ok(user_id: int) -> bool:
    today = datetime.utcnow().strftime("%Y-%m-%d")
    entry = _notif_daily.get(user_id)
    if entry is None or entry[1] != today:
        _notif_daily[user_id] = (0, today)
        entry = _notif_daily[user_id]
    count, _ = entry
    if count >= _RATE_LIMIT:
        return False
    _notif_daily[user_id] = (count + 1, today)
    return True


def _cached(key: tuple) -> Optional[dict]:
    entry = _notif_cache.get(key)
    if entry and (time.time() - entry[0]) < _CACHE_TTL:
        return entry[1]
    return None


def _set_cache(key: tuple, value: dict) -> None:
    _notif_cache[key] = (time.time(), value)


# ─── Schemas ─────────────────────────────────────────────────────────────────

class GenerateNotificationRequest(BaseModel):
    user_id: int
    notification_type: str       # quiz_ready | subscription_expiry | progress_update | ...
    context_data: Dict[str, Any] = {}


class SummarizeNotificationsRequest(BaseModel):
    notification_ids: List[int] = []
    notification_texts: List[str]   # [title + "  " + body, ...]


class ContentFitRequest(BaseModel):
    user_id: int
    content_id: int


class RevisionContentRequest(BaseModel):
    user_id: int
    # Optionnel : quand l'élève n'a ni quiz, ni téléchargement, ni objectif
    # exploitable, DeepSeek choisit lui-même la matière à partir de `level` et
    # `context_hint` (miroir de QuizContentRequest / generate_quiz_content).
    subject: Optional[str] = None
    topic: Optional[str] = None
    level: Optional[str] = None
    context_hint: Optional[str] = None
    #  easy | medium | hard, contrôle explicite de l'élève.
    difficulty: Optional[str] = None
    # Atelier WinAI : sources choisies par l'élève, contrôlées et traduites par le .NET.
    sources_filter: Optional[Dict[str, Any]] = None
    sources_context: Optional[str] = None


class QuizContentRequest(BaseModel):
    user_id: int
    subject: Optional[str] = None
    topic: Optional[str] = None
    level: Optional[str] = None
    context_hint: Optional[str] = None
    #  easy | medium | hard  contrôle explicite demandé par l'élève (bouton
    # "plus facile / plus dur"), distinct du niveau scolaire (`level`).
    difficulty: Optional[str] = None
    # Énoncés des questions des 2-3 derniers quiz IA du même élève sur cette
    # matière (QuizService.GenerateAIQuizAsync)  anti-répétition, "régénérer"
    # ne redonnait sinon quasi toujours le même quiz.
    recent_question_texts: List[str] = []
    # Atelier WinAI : sources choisies par l'élève, contrôlées et traduites par le .NET.
    sources_filter: Optional[Dict[str, Any]] = None
    sources_context: Optional[str] = None


async def _chosen_sources(body, current_user) -> tuple[str, list]:
    """Atelier WinAI : bloc de prompt tiré des sources choisies, et citations. Import tardif : la
    recherche RAG n'est chargée que si l'élève a choisi des sources."""
    if not (getattr(body, "sources_filter", None) or getattr(body, "sources_context", None)):
        return "", []
    from routes.winai_atelier_routes import sources_block
    block, citations = await sources_block(body, int(current_user.user_id))
    if not block.strip():
        return "", citations
    return (block + "\n\nAppuie le contenu en priorité sur ces sources choisies par l'élève ; "
            "n'invente rien qui les contredise.\n"), citations


# ─── 1. Generate smart notification ──────────────────────────────────────────

@smart_ai_router.post("/ai/generate-notification")
async def generate_notification(
    body: GenerateNotificationRequest,
    # Module 23 : SmartNotificationService (.NET) appelle cette route depuis des
    # tâches de fond, sans jeton utilisateur : jeton technique « ai.notification ».
    current_user: UserTokenData = Depends(require_user_or_service("ai.notification")),
):
    """
    Génère un titre + corps de notification personnalisés via DeepSeek.
    Cache 24h · Rate-limit 3/user/jour · Fallback sur message générique.
    """
    cache_key = (body.user_id, body.notification_type, str(sorted(body.context_data.items())))
    cached = _cached(cache_key)
    if cached:
        logger.info(f"[smart-notif] cache hit user={body.user_id} type={body.notification_type}")
        return cached

    if not _rate_ok(body.user_id):
        raise HTTPException(
            status_code=status.HTTP_429_TOO_MANY_REQUESTS,
            detail="Rate limit: max 3 notifications personnalisées par jour par utilisateur."
        )

    # Charger le prénom de l'utilisateur
    first_name = body.context_data.get("first_name", "")
    try:
        db = Database()
        session = db.SessionLocal()
        try:
            user = session.query(User).filter(User.Id == body.user_id).first()
            if user:
                first_name = user.FirstName or first_name
        finally:
            session.close()
    except Exception as e:
        logger.warning(f"Could not load user for notification: {e}")

    ctx_str = "\n".join(f"  {k}: {v}" for k, v in body.context_data.items())
    prenom_affiche = first_name or "l'utilisateur"

    prompt = (
        f"Tu es WinAI, l'assistant IA de WinPlus. Génère une notification mobile courte et personnalisée.\n\n"
        f"Prénom de l'utilisateur : {prenom_affiche}\n"
        f"Type de notification : {body.notification_type}\n"
        f"Données contextuelles :\n{ctx_str}\n\n"
        f"Génère UNIQUEMENT un JSON avec deux champs :\n"
        f'  "title": (max 60 caractères, accrocheur, personnel, commence par le prénom si possible)\n'
        f'  "body": (max 120 caractères, 1-2 phrases, ton chaleureux, info utile + invitation à agir)\n'
        f"Réponds en JSON pur, sans markdown."
        f"{language_directive()}"
    )

    try:
        client = get_deepseek_client()
        result = client.chat(
            messages=[{"role": "user", "content": prompt}],
            max_tokens=200,
            temperature=0.8
        )
        content = result.get("content", "").strip()
        # Strip code fences if any
        if content.startswith("```"):
            lines = content.split("\n")
            content = "\n".join(lines[1:]).rstrip("`").strip()

        import json as _json
        data = _json.loads(content)
        out = {
            "success": True,
            "title": str(data.get("title", ""))[:60],
            "body":  str(data.get("body",  ""))[:120],
        }
        _set_cache(cache_key, out)
        logger.info(f"[smart-notif] generated for user={body.user_id} type={body.notification_type}")
        return out
    except Exception as e:
        logger.error(f"[smart-notif] DeepSeek error: {e}")
        # Fallback générique  ne jamais lever d'erreur pour les notifications
        return {"success": False, "title": None, "body": None}


# ─── 2. Summarize unread notifications ───────────────────────────────────────

@smart_ai_router.post("/ai/summarize-notifications")
async def summarize_notifications(
    body: SummarizeNotificationsRequest,
    current_user: UserTokenData = Depends(verify_token),
):
    """
    Résume jusqu'à 50 notifications non lues en 3-5 bullet-points (DeepSeek).
    """
    if not body.notification_texts:
        raise HTTPException(status_code=400, detail="notification_texts est requis.")

    texts_sample = body.notification_texts[:50]
    texts_joined = "\n".join(f"- {t}" for t in texts_sample)

    prompt = (
        f"Tu es WinAI, l'assistant pédagogique de WinPlus.\n"
        f"Voici {len(texts_sample)} notifications non lues d'un utilisateur :\n\n"
        f"{texts_joined}\n\n"
        f"Résume les points importants en 3 à 5 bullet-points courts {in_language()}.\n"
        f"Format de chaque bullet : '• [point important]'\n"
        f"Sois concis, orienté action, ne répète pas les notifications mot pour mot.\n"
        f"Réponds UNIQUEMENT par les bullet-points, sans introduction ni conclusion."
    )

    try:
        client = get_deepseek_client()
        result = client.chat(
            messages=[{"role": "user", "content": prompt}],
            max_tokens=400,
            temperature=0.5
        )
        summary = result.get("content", "").strip()
        bullets = [line.strip() for line in summary.split("\n") if line.strip().startswith("•")]
        if not bullets:
            # Si DeepSeek n'a pas mis de bullet, on split par ligne
            bullets = [f"• {line.strip()}" for line in summary.split("\n") if line.strip()][:5]

        return {
            "success": True,
            "bullets": bullets,
            "count": len(body.notification_texts),
        }
    except Exception as e:
        logger.error(f"[summarize-notif] error: {e}")
        raise HTTPException(status_code=500, detail="Impossible de générer le résumé.")


# ─── 3. Content fit analysis ──────────────────────────────────────────────────

@smart_ai_router.post("/ai/content-fit-analysis")
async def content_fit_analysis(
    body: ContentFitRequest,
    current_user: UserTokenData = Depends(verify_token),
):
    """
    Analyse l'adéquation entre le profil d'un utilisateur et un contenu donné.
    Retourne : fit_score, explanation, warning, cta.
    """
    # Audit des accès du 28/11/2026 : user_id du corps imposé au compte du jeton
    # (défense en profondeur, le relais .NET l'impose aussi).
    body.user_id = int(current_user.user_id)
    db = Database()
    session = db.SessionLocal()
    try:
        # Charger le contenu
        subject = session.query(Subject).filter(Subject.Id == body.content_id).first()
        if not subject:
            raise HTTPException(status_code=404, detail="Contenu introuvable.")

        subject_title    = subject.Title or ""
        subject_category = subject.Category or ""
        subject_desc     = (subject.Description or "")[:200]

        # Charger les performances de l'utilisateur
        cutoff = datetime.utcnow() - timedelta(days=90)
        attempts = (
            session.query(QuizAttempt)
            .filter(QuizAttempt.UserId == body.user_id, QuizAttempt.CreatedAt >= cutoff)
            .all()
        )
        quiz_count = len(attempts)
        avg_score: Optional[float] = None
        if attempts:
            avg_score = sum(float(a.Score or 0) for a in attempts) / len(attempts)

        perf_text = (
            f"{quiz_count} quiz tentés, score moyen {avg_score:.0f}%"
            if avg_score is not None
            else "Historique insuffisant (moins de 5 quiz)"
        )
        confidence_note = (
            f"Confiance élevée ({quiz_count} données)"
            if quiz_count >= 10
            else f"Données limitées ({quiz_count} quiz, résultat indicatif)"
        )
    finally:
        session.close()

    prompt = (
        f"Tu es WinAI, conseiller pédagogique de WinPlus.\n"
        f"Un utilisateur consulte le contenu suivant avant de l'acheter :\n"
        f"  Titre : {subject_title}\n"
        f"  Catégorie : {subject_category}\n"
        f"  Description : {subject_desc}\n\n"
        f"Profil utilisateur : {perf_text}.\n\n"
        f"Analyse l'adéquation et réponds UNIQUEMENT en JSON (sans markdown) :\n"
        "{\n"
        '  "fit_score": 0.XX,  // entre 0 et 1\n'
        '  "explanation": "...",  // 1-2 phrases, pourquoi ce contenu est/n\'est pas adapté\n'
        '  "warning": null,  // null ou phrase d\'avertissement si contenu redondant/inadapté\n'
        '  "cta": "Très recommandé pour toi"  // parmi : "Très recommandé pour toi" | "Recommandé" | "Optionnel" | "Déjà couvert"\n'
        "}"
        f"{language_directive()}"
    )

    try:
        client = get_deepseek_client()
        result = client.chat(
            messages=[{"role": "user", "content": prompt}],
            max_tokens=300,
            temperature=0.4
        )
        content = result.get("content", "").strip()
        if content.startswith("```"):
            lines = content.split("\n")
            content = "\n".join(lines[1:]).rstrip("`").strip()

        import json as _json
        data = _json.loads(content)

        fit_score = float(data.get("fit_score", 0.5))
        return {
            "success": True,
            "fit_score": round(min(max(fit_score, 0.0), 1.0), 2),
            "explanation": str(data.get("explanation", ""))[:300],
            "warning": data.get("warning"),
            "cta": data.get("cta", "Recommandé"),
            "confidence_note": confidence_note,
            "quiz_count": quiz_count,
        }
    except Exception as e:
        logger.error(f"[content-fit] error: {e}")
        raise HTTPException(status_code=500, detail="Analyse impossible pour le moment.")


@smart_ai_router.post("/revisions/generate-content", tags=["ai"])
async def generate_revision_content(
    body: RevisionContentRequest,
    current_user: UserTokenData = Depends(verify_token),
):
    """
    Génère une fiche de révision personnalisée pour un élève, à partir de :
      - ses erreurs récentes de quiz dans la matière (QuizMistakes)  ce qu'il
        faut vraiment revoir, pas un résumé générique du chapitre ;
      - les épreuves qu'il a téléchargées récemment  le niveau/contexte réel
        de ce qu'il étudie ;
      - ses objectifs actifs  pour orienter le ton (échéance proche = plus
        direct et pratique).
    Le .NET (RevisionsController) enregistre le résultat comme une nouvelle
    Revision (IsAIGenerated=true) et l'attribue à l'élève.
    """
    db = Database()
    session = db.SessionLocal()
    try:
        cutoff = datetime.utcnow() - timedelta(days=60)

        mistakes_text = "Aucune erreur récente enregistrée : base-toi sur les fondamentaux du sujet."
        if body.subject:
            mistakes = (
                session.query(QuizMistake)
                .filter(
                    QuizMistake.UserId == body.user_id,
                    QuizMistake.Subject == body.subject,
                    QuizMistake.CreatedAt >= cutoff,
                )
                .order_by(QuizMistake.CreatedAt.desc())
                .limit(10)
                .all()
            )
            mistakes_text = "\n".join(
                f"- {m.Question[:200]}"
                + (f" (réponse donnée : {m.GivenAnswer})" if m.GivenAnswer else "")
                + (f" (bonne réponse : {m.CorrectAnswer})" if m.CorrectAnswer else "")
                for m in mistakes
            ) or mistakes_text

        downloads = (
            session.query(Subject.Title)
            .join(DownloadHistory, DownloadHistory.SubjectId == Subject.Id)
            .filter(DownloadHistory.UserId == body.user_id)
            .order_by(DownloadHistory.CreatedAt.desc())
            .limit(5)
            .all()
        )
        downloads_text = ", ".join(d[0] for d in downloads) or "aucune épreuve téléchargée récemment"

        goals = (
            session.query(Goal)
            .filter(Goal.UserId == body.user_id, Goal.Status == "active")
            .order_by(Goal.TargetDate.asc())
            .limit(3)
            .all()
        )
        goals_text = "; ".join(g.Title for g in goals if g.Title) or "aucun objectif défini"
    finally:
        session.close()

    # Module 16 (lot 6) : style d'apprentissage + matières réellement
    # inscrites, en complément des lacunes/téléchargements/objectifs déjà
    # exploités ci-dessus. N'importe jamais le texte du style si vide (élève
    # sans style renseigné)  génération inchangée dans ce cas.
    style_instruction, enrolled_subjects = _load_student_generation_signals(body.user_id)
    style_block = f"\n[Style d'apprentissage de l'élève]\n{style_instruction}\n" if style_instruction else ""
    enrolled_line = f"Matières dans lesquelles l'élève est inscrit : {', '.join(enrolled_subjects)}.\n" if enrolled_subjects else ""

    topic_line = f"Sous-thème demandé : {body.topic}\n" if body.topic else ""
    level_line = f"Niveau scolaire de l'élève : {body.level}.\n" if body.level else ""

    difficulty = (body.difficulty or "").strip().lower()
    if difficulty not in ("easy", "medium", "hard"):
        difficulty = None
    difficulty_line = f"Calibre la fiche pour une difficulté {difficulty}.\n" if difficulty else ""

    if body.subject:
        subject_line = f"Rédige une fiche de révision personnalisée en {body.subject}.\n"
        subject_json_field = ""
        context_lines = (
            f"Erreurs récentes de l'élève dans cette matière :\n{mistakes_text}\n\n"
            f"Épreuves récemment téléchargées (contexte de niveau) : {downloads_text}\n"
            f"Objectifs actifs de l'élève : {goals_text}\n\n"
        )
    else:
        # Repli "niveau seul" (RevisionService.GenerateAIRevisionAsync,
        # Phase 3)  ni quiz, ni téléchargement, ni objectif exploitable :
        # DeepSeek choisit lui-même une matière utile à partir du niveau
        # scolaire et du contexte fourni, comme generate_quiz_content.
        subject_line = (
            f"Aucune matière n'est précisée : choisis toi-même celle qui aidera le plus cet élève, "
            f"à partir de son niveau scolaire et des indices suivants : {body.context_hint or 'aucun indice disponible'}.\n"
        )
        subject_json_field = '"subject": "...",  // la matière que tu as choisie\n  '
        context_lines = (
            f"Épreuves récemment téléchargées (contexte de niveau) : {downloads_text}\n"
            f"Objectifs actifs de l'élève : {goals_text}\n\n"
        )

    sources_text, citations = await _chosen_sources(body, current_user)

    prompt = (
        f"Tu es WinAI, professeur particulier pour un lycéen camerounais préparant ses examens.\n"
        f"{subject_line}{level_line}{topic_line}{difficulty_line}{enrolled_line}{style_block}\n"
        f"{context_lines}{sources_text}"
        f"Concentre la fiche sur ce que l'élève a réellement raté ou doit travailler en priorité, pas "
        f"un résumé générique du programme. La fiche doit être TRÈS DÉTAILLÉE et TRÈS BIEN EXPLIQUÉE, "
        f"comme un vrai cours particulier, au niveau exact de la classe et du programme officiel "
        f"camerounais. Elle est affichée page par page (une page par section « ## »), dans cet ordre :\n"
        f"## Objectifs (ce que l'élève saura faire)\n"
        f"## L'essentiel du cours (définitions, propriétés, formules avec unités, expliquées simplement)\n"
        f"## Comprendre (l'idée intuitive, une analogie de la vie courante au Cameroun, et la description "
        f"d'un schéma ou d'une figure à dessiner)\n"
        f"## Méthode pas à pas (étapes numérotées pour résoudre les exercices types)\n"
        f"## Exemples résolus (au moins deux, entièrement détaillés, chaque étape justifiée)\n"
        f"## Erreurs fréquentes (les pièges, et comment les éviter)\n"
        f"## Exercices d'application (trois exercices de difficulté croissante, avec corrigé détaillé)\n"
        f"## À retenir (cinq à huit points)\n"
        f"Réponds UNIQUEMENT en JSON (sans balises markdown autour) :\n"
        "{\n"
        f"  {subject_json_field}"
        '"title": "...",  // court, spécifique au sous-thème réellement travaillé\n'
        '  "content_markdown": "...",  // fiche complète en Markdown : ## sections, explications, '
        'exemples chiffrés, astuces méthode : 1200 à 1800 mots\n'
        '  "difficulty": "easy" | "medium" | "hard",\n'
        '  "estimated_duration_minutes": 15\n'
        "}"
        f"{language_directive()}"
    )

    import json as _json
    import re as _re

    client = get_deepseek_client()
    # 400-700 mots de Markdown + titre + échappement JSON (les formules LaTeX
    # doublent leurs backslashes) dépassaient régulièrement 2200 tokens et
    # coupaient la réponse en plein milieu d'une chaîne JSON (finish_reason
    # "length")  json.loads() échouait alors systématiquement en aval. Un
    # deuxième essai avec un budget plus large rattrape ce cas au lieu de
    # renvoyer une 500 à chaque fois que la fiche générée est un peu longue.
    attempts = [6000, 8000]
    raw = ""
    last_error: Optional[Exception] = None

    for max_tokens in attempts:
        try:
            result = client.chat(
                messages=[{"role": "user", "content": prompt}],
                max_tokens=max_tokens,
                temperature=0.5,
            )
            raw = result.get("content", "").strip()
            truncated = result.get("finish_reason") == "length"
            content = raw
            if content.startswith("```"):
                lines = content.split("\n")
                content = "\n".join(lines[1:]).rstrip("`").strip()

            # DeepSeek ajoute parfois une phrase avant/après le JSON malgré la
            # consigne ("Voici la fiche : {...}")  json.loads() plantait alors
            # immédiatement sur tout le bloc. Même extraction par regex que
            # generate_quiz_content, pour ne garder que l'objet JSON lui-même.
            match = _re.search(r"\{.*\}", content, _re.DOTALL)
            if not match:
                raise ValueError(
                    "Aucun objet JSON trouvé dans la réponse de DeepSeek"
                    + (" (réponse tronquée par max_tokens)." if truncated else ".")
                )
            data = _json.loads(match.group())

            chosen_subject = body.subject or data.get("subject")
            content_markdown = str(data.get("content_markdown") or "")
            if not content_markdown.strip():
                raise ValueError("content_markdown vide dans la réponse de DeepSeek.")

            return {
                "success": True,
                "subject": chosen_subject,
                "title": str(data.get("title") or (f"Révision  {chosen_subject}" if chosen_subject else "Fiche de révision"))[:255],
                "content_markdown": content_markdown,
                "difficulty": data.get("difficulty") if data.get("difficulty") in ("easy", "medium", "hard") else (difficulty or "medium"),
                "estimated_duration_minutes": int(data.get("estimated_duration_minutes") or 15),
                **({"citations": citations} if citations else {}),
            }
        except Exception as e:
            last_error = e
            logger.warning(f"[revision-content] attempt with max_tokens={max_tokens} failed: {e}  raw: {raw[:500]!r}")
            continue

    logger.error(f"[revision-content] error after {len(attempts)} attempts: {last_error}  raw DeepSeek content: {raw[:500]!r}")
    raise HTTPException(status_code=500, detail="Génération de la fiche impossible pour le moment.")


QUIZ_QUESTION_COUNT = 8

_LETTERS = "ABCDEFGH"


def _repair_json_escapes(text: str) -> str:
    """Double les barres obliques invalides en JSON (frac, sqrt, alpha… précédés d'une barre)
    écrits par DeepSeek dans les formules) : json.loads rejetait tout le quiz."""
    import re as _re
    # Commandes LaTeX qui commencent par une lettre d'échappement JSON valide
    # (\frac = « \f » + rac, \times = « \t » + imes…) : protégées d'abord.
    text = _re.sub(
        r'(?<!\\)\\(frac|dfrac|sqrt|times|theta|tau|text|tan|beta|bar|binom|nabla|neq|nu|ne|rho|right|rightarrow|'
        r'vec|forall|nabla|lambda|left|leq|le|geq|ge|cdot|cdots|ldots|pi|Delta|delta|mu|sigma|omega|Omega|infty|'
        r'overline|int|sum|lim|log|ln|sin|cos|approx|pm|div|mathrm|mathbf|begin|end|alpha|gamma|epsilon|varepsilon|'
        r'phi|varphi|psi|in|notin|cup|cap|subset|equiv|propto|circ|degree|quad|prime)(?![A-Za-z])',
        r'\\\\\1', text)
    # Puis toute barre suivie d'un caractère non autorisé en JSON est doublée
    # (lecture par paires : une barre déjà doublée reste telle quelle).
    return _re.sub(r'\\(.)', lambda m: m.group(0) if m.group(1) in '"\\/bfnrtu' else '\\\\' + m.group(1), text, flags=_re.DOTALL)


def _parse_quiz_payload(raw: str) -> dict:
    """Objet JSON du quiz, même abîmé : réparation des échappements, puis, si la
    réponse a été coupée (max_tokens), récupération question par question."""
    import re as _re
    import json as _json
    content = raw.strip()
    if content.startswith("```"):
        content = "\n".join(content.split("\n")[1:]).rstrip("`").strip()
    match = _re.search(r"\{.*\}", content, _re.DOTALL)
    for candidate in ([match.group()] if match else []):
        for text in (_repair_json_escapes(candidate), candidate):
            try:
                return _json.loads(text)
            except _json.JSONDecodeError:
                pass
    # Réponse tronquée : on garde chaque question complète {"id"… "explanation":"…"}.
    fixed = _repair_json_escapes(content)
    questions = []
    for m in _re.finditer(r'\{\s*"id"\s*:.*?"explanation"\s*:\s*"(?:[^"\\]|\\.)*"\s*\}', fixed, _re.DOTALL):
        try:
            questions.append(_json.loads(m.group()))
        except _json.JSONDecodeError:
            continue
    subject = _re.search(r'"subject"\s*:\s*"([^"]+)"', fixed)
    return {"questions": questions, **({"subject": subject.group(1)} if subject else {})}


def _match_correct(options: list, correct: str):
    """Bonne réponse exprimée comme l'une des options : texte exact, texte sans
    la lettre, ou simple lettre (« B », « B) »)."""
    import re as _re
    if correct in options:
        return correct
    c = correct.strip()
    strip = lambda o: _re.sub(r"^\s*[A-Ha-h]\s*[\)\.:\-]\s*", "", o).strip().lower()
    for o in options:
        if strip(o) == strip(c) and strip(c):
            return o
    letter = _re.match(r"^\s*([A-Ha-h])\s*[\)\.:\-]?\s*$", c)
    if letter:
        idx = _LETTERS.index(letter.group(1).upper())
        if idx < len(options):
            return options[idx]
    return None


def _shuffle_options(options: list, correct: str):
    """Options sans lettre, dédoublonnées, mélangées puis relettrées A), B)…
    (le modèle met souvent la bonne réponse au même rang). Renvoie
    (options, bonne réponse) ou (None, None) si la question est inexploitable
    (moins de trois options distinctes)."""
    import re as _re
    import random as _random
    strip = lambda o: _re.sub(r"^\s*[A-Ha-h]\s*[\)\.:\-]\s*", "", str(o)).strip()
    texts, seen = [], set()
    for o in options:
        t = strip(o)
        if t and t.lower() not in seen:
            seen.add(t.lower())
            texts.append(t)
    good = strip(correct)
    if len(texts) < 3 or good.lower() not in seen:
        return None, None
    _random.shuffle(texts)
    lettered = [f"{_LETTERS[i]}) {t}" for i, t in enumerate(texts)]
    new_correct = next(l for l, t in zip(lettered, texts) if t.lower() == good.lower())
    return lettered, new_correct


@smart_ai_router.post("/quizzes/generate-content", tags=["ai"])
async def generate_quiz_content(
    body: QuizContentRequest,
    current_user: UserTokenData = Depends(verify_token),
):
    """
    Génère un quiz d'entraînement (QCM). Deux cas :
      - body.subject fourni : ciblé sur les erreurs récentes de l'élève dans
        cette matière quand elles existent (QuizMistakes), sinon questions
        standards de niveau lycée/examens camerounais ;
      - body.subject absent (élève sans historique de quiz) : DeepSeek choisit
        lui-même la matière la plus utile à partir du niveau scolaire et du
        contexte fourni (objectifs actifs), et la renvoie dans la réponse.
    Même forme de réponse que /api/exam-quiz/generate ({success, data:
    {questions, subject}}) pour que le .NET (QuizService) réutilise le même
    parseur.
    """
    mistakes_text = ""
    if body.subject:
        db = Database()
        session = db.SessionLocal()
        try:
            cutoff = datetime.utcnow() - timedelta(days=60)
            mistakes = (
                session.query(QuizMistake)
                .filter(
                    QuizMistake.UserId == body.user_id,
                    QuizMistake.Subject == body.subject,
                    QuizMistake.CreatedAt >= cutoff,
                )
                .order_by(QuizMistake.CreatedAt.desc())
                .limit(8)
                .all()
            )
            mistakes_text = "\n".join(f"- {m.Question[:200]}" for m in mistakes)
        finally:
            session.close()

    topic_line = f"Sous-thème : {body.topic}\n" if body.topic else ""
    level_line = f"Niveau scolaire de l'élève : {body.level}.\n" if body.level else ""

    difficulty = (body.difficulty or "").strip().lower()
    if difficulty not in ("easy", "medium", "hard"):
        difficulty = "medium"
    DIFFICULTY_LINES = {
        "easy": "Toutes les questions doivent être FACILES : une seule notion par question, "
                "distracteurs clairement faux, aucun piège.\n",
        "medium": "Mélange les niveaux de difficulté (facile à moyen), avec une ou deux "
                  "questions plus difficiles en fin de quiz.\n",
        # Niveau « difficile » choisi par l'élève : il doit vraiment l'être.
        "hard": (
            "NIVEAU DIFFICILE EXIGÉ (c'est l'élève qui l'a demandé, ne le ménage pas) :\n"
            "- chaque question demande au moins deux ou trois étapes de raisonnement ou de calcul, jamais "
            "une simple restitution de cours ni une définition ;\n"
            "- niveau des meilleurs sujets du BEPC, du Probatoire, du Baccalauréat et des concours d'entrée "
            "(ENS, Polytechnique, ENSET, médecine) pour cette classe, sans sortir du programme de la classe ;\n"
            "- combine au moins deux notions du chapitre dans plusieurs questions ; données numériques non "
            "triviales (fractions, décimaux, unités à convertir) ;\n"
            "- les quatre options sont toutes plausibles : chaque mauvaise réponse correspond à une erreur "
            "classique précise (signe, condition oubliée, unité, confusion de formule, cas limite) ;\n"
            "- au moins deux questions-pièges où l'intuition mène à une mauvaise réponse ;\n"
            "- l'explication détaille la solution pas à pas et dit pourquoi chaque distracteur est faux.\n"
        ),
    }
    difficulty_line = DIFFICULTY_LINES[difficulty]

    if body.subject:
        subject_line = f"Matière : {body.subject}.\n"
        subject_json_field = ""
        context_line = (
            f"L'élève a récemment eu du mal avec des questions proches de celles-ci "
            f"(reste sur les mêmes notions, formulations différentes) :\n{mistakes_text}\n\n"
            if mistakes_text else
            "Aucune erreur récente enregistrée : couvre les notions fondamentales du programme.\n\n"
        )
    else:
        subject_line = (
            f"Aucune matière n'est précisée : choisis toi-même celle qui aidera le plus cet élève, "
            f"à partir de son niveau scolaire et des indices suivants : {body.context_hint or 'aucun indice disponible'}.\n"
        )
        subject_json_field = '"subject":"...",  // la matière que tu as choisie\n  '
        context_line = ""

    variety_line = (
        "Varie les formats de question (définition, calcul, mise en situation concrète, analyse "
        "d'erreur, vrai/faux justifié, application directe du cours...) et ne réutilise jamais deux "
        "fois le même énoncé-type dans ce quiz.\n"
    )
    avoid_repeat_line = ""
    if body.recent_question_texts:
        recent_list = "\n".join(f"- {q[:200]}" for q in body.recent_question_texts[:15])
        avoid_repeat_line = (
            f"L'élève a déjà eu ces questions dans un quiz précédent sur cette matière : ne les répète "
            f"PAS, même reformulées, choisis d'autres notions ou d'autres angles :\n{recent_list}\n\n"
        )

    # Module 16 (lot 6) : style d'apprentissage + matières réellement
    # inscrites, jusqu'ici absents de ce générateur (seuls les lacunes et le
    # niveau l'étaient déjà). Chaîne vide si rien à ajouter  comportement
    # inchangé pour un élève sans style renseigné.
    style_instruction, enrolled_subjects = _load_student_generation_signals(body.user_id)
    style_line = f"\n[Style d'apprentissage de l'élève]\n{style_instruction}\n" if style_instruction else ""
    enrolled_line = f"Matières dans lesquelles l'élève est inscrit : {', '.join(enrolled_subjects)}.\n" if enrolled_subjects else ""

    quality_line = (
        "Qualité exigée pour CHAQUE question :\n"
        "- énoncé autonome, précis et sans ambiguïté, conforme au programme officiel de la classe"
        + (" et centré sur le chapitre indiqué (aucune question hors de ce chapitre)" if body.topic else "") + " ;\n"
        "- une et une seule bonne réponse, vérifiée : refais chaque calcul avant de répondre, et "
        "l'explication doit conduire exactement à la bonne réponse ;\n"
        "- quatre options distinctes, de même nature et de longueur comparable ; jamais « toutes les "
        "réponses », « aucune des réponses » ni « A et B » ;\n"
        "- la question nomme explicitement la notion travaillée (ex. « équation du second degré », "
        "« chute libre », « photosynthèse », « figure de style ») ;\n"
        "- formules en texte simple avec les symboles Unicode (x², √, π, ≤, →, ×), jamais de LaTeX "
        "ni de barres obliques inversées ;\n"
        "- français correct, vocabulaire et exemples du contexte camerounais quand c'est naturel.\n"
    )
    sources_text, citations = await _chosen_sources(body, current_user)

    prompt = (
        f"Génère exactement {QUIZ_QUESTION_COUNT} questions à choix multiples de niveau lycée/examens "
        f"camerounais.\n{subject_line}{level_line}{topic_line}{enrolled_line}\n{context_line}{sources_text}"
        f"{difficulty_line}{quality_line}{variety_line}{avoid_repeat_line}{style_line}"
        f'Format JSON strict, un objet unique : '
        f'{{{subject_json_field}"questions":[{{"id":"q1","question":"...",'
        f'"options":["A) ...","B) ...","C) ...","D) ..."],'
        f'"correctAnswer":"B) ...","explanation":"..."}}]}} '
        f"correctAnswer doit correspondre EXACTEMENT à une des chaînes de options. "
        f"Réponds UNIQUEMENT avec cet objet JSON, sans texte autour ni balises de code."
        f"{language_directive()}"
    )
    system = (
        "Tu es WinAI, expert en évaluation pédagogique pour les examens camerounais. "
        "Tu génères des QCM rigoureux et pertinents, jamais de questions hors sujet."
    )

    raw = ""
    try:
        client = get_deepseek_client()
        questions = []
        chosen_subject = body.subject
        base_tokens = 4200 if difficulty == "hard" else 3000
        for attempt, max_tokens in enumerate((base_tokens, base_tokens + 2400)):
          result = client.chat(
            messages=[{"role": "user", "content": prompt}],
            system_prompt=system,
            # 2200 tokens laissait parfois le JSON coupé en fin de génération
            # une fois les consignes de variété/anti-répétition ajoutées
            # (explications plus longues par question)  json.loads() sur un
            # objet tronqué levait alors une exception non gérée (500 générique
            # au lieu du 422 "réessaie" prévu pour une génération ratée).
            max_tokens=max_tokens,
            temperature=0.6 if difficulty == "hard" else 0.5,
          )
          raw = result.get("content", "").strip()
          payload = _parse_quiz_payload(raw)
          chosen_subject = body.subject or payload.get("subject")
          questions = []
          for i, q in enumerate((payload.get("questions") or [])[:QUIZ_QUESTION_COUNT]):
            if not isinstance(q, dict):
                continue
            options = [str(o) for o in q.get("options", [])]
            correct = _match_correct(options, str(q.get("correctAnswer", ""))) if options else None
            if not correct or not str(q.get("question", "")).strip():
                continue
            options, correct = _shuffle_options(options, correct)
            if options is None:
                continue
            questions.append({
                "id": str(q.get("id") or f"q{i + 1}"),
                "question": str(q.get("question", "")).strip(),
                "options": options,
                "correctAnswer": correct,
                "explanation": str(q.get("explanation", "")).strip(),
            })
          # Au moins la moitié des questions demandées : sinon on retente une fois.
          if len(questions) >= QUIZ_QUESTION_COUNT // 2:
            break
          logger.warning(f"[quiz-content] essai {attempt + 1} : {len(questions)} question(s) valides, finish_reason={result.get('finish_reason')}")

        if not questions:
            raise HTTPException(status_code=422, detail="La génération des questions a échoué. Réessaie.")

        return {"success": True, "data": {"questions": questions, "subject": chosen_subject, "difficulty": difficulty},
                **({"citations": citations} if citations else {})}
    except HTTPException:
        raise
    except Exception as e:
        logger.error(f"[quiz-content] error: {e}  raw DeepSeek content: {raw[:500]!r}")
        raise HTTPException(status_code=500, detail="Génération du quiz impossible pour le moment.")
