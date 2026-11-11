# Issue tracker: GitHub

Use the `gh` CLI; the origin remote points to `vadash/StoneText`, so infer the repo from it.

## Conventions

- Create: `gh issue create --title "..." --body-file <path>`.
- Read: `gh issue view <number> --json number,title,body,... --jq .body` (redirect to a file when long); `--comments` only for threads. `--comments` truncates long bodies.
- List: `gh issue list --state open --json number,title,body,labels,comments`, adding label and state filters as needed.
- Comment: `gh issue comment <number> --body-file <path>`.
- Apply or remove labels: `gh issue edit <number> --add-label "..."` or `--remove-label "..."`.
- Close: `gh issue close <number> --comment "..."`; for a long closing explanation, post a comment from a file first.

Write multi-line bodies to a temporary file and pass its path with `--body-file`, then remove it.

## Pull requests as a triage surface

PRs are not a request surface. If that ever changes, triage them with the same labels and states: `gh pr view <number> --comments`, `gh pr diff <number>`, and `gh api repos/<owner>/<repo>/pulls --method GET -f state=open --paginate`, keeping PRs whose `author_association` is CONTRIBUTOR, FIRST_TIME_CONTRIBUTOR, or NONE and excluding OWNER, MEMBER, and COLLABORATOR; comment, label, or close with the corresponding `gh pr` command.

Issues and PRs share a number space; resolve an ambiguous reference with `gh pr view <number>`, falling back to `gh issue view <number>`.

## Skill operations

- "Publish to the issue tracker": create a GitHub issue.
- "Fetch the relevant ticket": run `gh issue view <number> --json number,title,body,... --jq .body`.

## Wayfinding operations

Used by `/wayfinder`; the map is one issue with child issues as tickets.

- Map: label it `wayfinder:map` and keep Notes, Decisions-so-far, and Fog in its body.
- Child: link it as a GitHub sub-issue; if unavailable, add it to a task list in the map and put `Part of #<map>` at the top of the child body. Label it `wayfinder:<type>` — research, prototype, grilling, or task.
- Blocking: use native issue dependencies, `gh api --method POST repos/<owner>/<repo>/issues/<child>/dependencies/blocked_by -F issue_id=<blocker-db-id>`, with the database ID from `gh api repos/<owner>/<repo>/issues/<blocker> --jq .id`; if unavailable, put `Blocked by: #<n>, #<n>` at the top of the child body.
- Frontier: consider open children in map order, excluding assigned tickets and tickets with an open blocker; native dependencies expose the open blocker count as `issue_dependencies_summary.blocked_by`.
- Claim: `gh issue edit <number> --add-assignee @me`, before starting work.
- Resolve: comment with the answer, close the child, then append a gist and link to the map's Decisions-so-far.
