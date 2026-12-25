#!/usr/bin/env bash
# Stop hook: when Claude finishes a turn, commit the changes to tracked files and push them to a branch.
# Rules (CLAUDE.md): never push to main/master, never force, this hook commits tracked files only (new ones are added by hand).
cd "${CLAUDE_PROJECT_DIR:-$(dirname "$0")/../..}" || exit 0
git rev-parse --is-inside-work-tree >/dev/null 2>&1 || exit 0

branch=$(git symbolic-ref -q --short HEAD)
changed() { git diff --no-renames --name-only --diff-filter=MDT HEAD; }
unpushed() { git log --oneline HEAD --not --remotes=origin 2>/dev/null; }
[ -n "$(changed)$(unpushed)" ] || exit 0

# On main (or a detached HEAD): move to a work branch first.
case "$branch" in
    ""|main|master)
        branch="claude/auto-$(date +%Y%m%d-%H%M%S)"
        git switch -q -c "$branch" || exit 0 ;;
esac

if [ -n "$(changed)" ]; then
    count=$(changed | wc -l | tr -d ' ')
    # Only these paths are committed: a new file stays out, even if it is already staged.
    git diff --no-renames --name-only --diff-filter=MDT -z HEAD |
        git --literal-pathspecs commit -q -m "Update $(date '+%Y-%m-%d %H:%M') ($count file(s))" \
            --pathspec-from-file=- --pathspec-file-nul || exit 0
fi

GIT_TERMINAL_PROMPT=0 git push -q -u origin "HEAD:refs/heads/$branch" 2>&1 | tail -3
exit 0
