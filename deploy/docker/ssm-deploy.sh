#!/usr/bin/env bash
# Lance winplus-deployer sur une machine par Session Manager, depuis GitHub Actions.
#   ssm-deploy.sh <production|integration> <deploy|rollback|status> <sha du commit>
# Le rôle OIDC du workflow n'autorise que le document winplus-<environnement>-deployer
# sur la machine de cet environnement : ni shell libre, ni port SSH ouvert.
set -euo pipefail

env_name="${1:-}"; action="${2:-}"; sha="${3:-}"
case "$env_name" in
  production)  instance=i-01277d5f6fd35331a ;;
  # Provisoire (31/12/2026) : l'intégration tourne sur la machine de production, cloisonnée.
  # Sa machine à elle, arrêtée : i-06ae3811f9b343cec.
  integration) instance=i-01277d5f6fd35331a ;;
  *) echo "::error::environnement inconnu : '$env_name'"; exit 2 ;;
esac
[[ "$action" =~ ^(deploy|rollback|status)$ ]] || { echo "::error::action inconnue : '$action'"; exit 2; }
[[ "$sha" =~ ^[0-9a-f]{40}$ ]] || { echo "::error::sha complet attendu"; exit 2; }

if ! id=$(aws ssm send-command --instance-ids "$instance" \
      --document-name "winplus-$env_name-deployer" \
      --parameters "Action=$action,Version=$sha" \
      --query Command.CommandId --output text); then
  echo "::error::Commande refusée. La machine est éteinte de 22 h à 6 h (heure de Douala) : relancer le job quand elle est allumée."
  exit 1
fi
echo "commande SSM $id ($action $sha, $env_name)"

status=Pending
for _ in $(seq 1 200); do   # 25 min au plus, durée limite du document
  sleep 7.5
  status=$(aws ssm get-command-invocation --command-id "$id" --instance-id "$instance" \
             --query Status --output text 2>/dev/null || echo Pending)
  case "$status" in Pending|InProgress|Delayed) ;; *) break ;; esac
done

# winplus-deployer n'écrit ici que les étapes : les journaux des conteneurs
# restent sur la machine (ce dépôt et ses journaux Actions sont publics).
aws ssm get-command-invocation --command-id "$id" --instance-id "$instance" \
  --query '[StandardOutputContent,StandardErrorContent]' --output text
[ "$status" = Success ] || { echo "::error::$action $env_name : $status"; exit 1; }
