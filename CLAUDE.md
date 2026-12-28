# Règles du projet

- **Toujours pousser sur `main`** : une fois le travail testé, le commiter et le pousser sur `main`, sans attendre que je
  le demande. Jamais de force-push.
- Le hook Stop (`.claude/hooks/auto-push.sh`) reste un filet de sécurité : il commite en fin de tour les fichiers déjà
  suivis et les pousse sur la branche courante (depuis `main`, il crée d'abord une branche `claude/auto-...`, pour ne pas
  publier un travail non vérifié).
