# Règles du projet

- **Push sur `main` seulement quand je le demande** : sinon, commiter et pousser sur une branche de travail (`claude/...`).
  Jamais de force-push.
- Le hook Stop (`.claude/hooks/auto-push.sh`) commite en fin de tour les fichiers déjà suivis et les pousse sur la
  branche courante (depuis `main`, il crée d'abord une branche `claude/auto-...`).
