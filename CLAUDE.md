# Règles du projet

- **Jamais de push sur `main`** : commiter et pousser sur une branche de travail (`claude/...`). Jamais de force-push.
- **Les nouveaux fichiers demandent mon accord** avant d'être ajoutés à git.
- Le hook Stop (`.claude/hooks/auto-push.sh`) commite en fin de tour les fichiers déjà suivis et les pousse sur la
  branche courante (depuis `main`, il crée d'abord une branche `claude/auto-...`).
