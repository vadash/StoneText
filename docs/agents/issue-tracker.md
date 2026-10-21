# Issue tracker: GitHub

Issues and specs live in GitHub Issues. Use the `gh` CLI.
The origin remote points to `vadash/StoneText`; infer the repo from the remote.

## Conventions

- Create: `gh issue create --title "..." --body-file <path>`.
- Read: `gh issue view <number> --comments`. Fetch labels when needed.
- List: `gh issue list --state open --json number,title,body,labels,comments`.
  Add label and state filters as needed.
- Comment: `gh issue comment <number> --body-file <path>`.
- Apply or remove labels: `gh issue edit <number> --add-label "..."`
  or `--remove-label "..."`.
- Close: `gh issue close <number> --comment "..."`.
  For a long closing explanation, post a comment from a file first.

Write multi-line bodies to a temporary file and pass its path with
`--body-file`. Remove the temporary file after use.

## Pull requests as a triage surface

**PRs as a request surface: no.**

When set to yes, use the same triage labels and states for external PRs:

- Read: `gh pr view <number> --comments` and `gh pr diff <number>`.
- List: `gh api repos/<owner>/<repo>/pulls --method GET -f state=open --paginate`.
  Keep PRs whose `author_association` is CONTRIBUTOR, FIRST_TIME_CONTRIBUTOR,
  or NONE; exclude OWNER, MEMBER, and COLLABORATOR.
- Comment, label, or close with the corresponding `gh pr` commands.

Issues and PRs share a number space. For an ambiguous reference,
resolve with `gh pr view <number>` and fall back to `gh issue view <number>`.

## Skill operations

- "Publish to the issue tracker": create a GitHub issue.
- "Fetch the relevant ticket": run `gh issue view <number> --comments`.

## Wayfinding operations

Used by `/wayfinder`. The map is one issue with child issues as tickets.

- Map: label it `wayfinder:map`; keep Notes, Decisions-so-far, and Fog
  in its body.
- Child: link it as a GitHub sub-issue. If unavailable, add it to a task
  list in the map and put `Part of #<map>` at the top of the child body.
  Label it `wayfinder:<type>`: research, prototype, grilling, or task.
- Blocking: use native issue dependencies. Add a blocker with
  `gh api --method POST repos/<owner>/<repo>/issues/<child>/dependencies/blocked_by -F issue_id=<blocker-db-id>`.
  Obtain the database ID with
  `gh api repos/<owner>/<repo>/issues/<blocker> --jq .id`.
  If unavailable, put `Blocked by: #<n>, #<n>` at the top of the child body.
- Frontier: consider open children in map order. Exclude assigned tickets
  and tickets with an open blocker. Native dependencies expose the open
  blocker count as `issue_dependencies_summary.blocked_by`.
- Claim: `gh issue edit <number> --add-assignee @me`, before starting work.
- Resolve: comment with the answer, close the child, then append a gist
  and link to the map's Decisions-so-far.
