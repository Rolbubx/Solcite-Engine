# Règles du projet

- **Toujours pousser sur `main`** : une fois le travail vérifié, commiter et pousser sur `main`, sans me demander.
  Jamais de force-push.
- Le hook Stop (`.claude/hooks/auto-push.sh`) commite en fin de tour les fichiers déjà suivis et les pousse sur la
  branche courante (`main` comprise).
