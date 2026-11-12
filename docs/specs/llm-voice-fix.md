# LLM voice fix-up — build-ready spec

Status: build-ready. Composed 2026-11-11 from the closed decisions of the LLM voice-fix map; no
implementation is part of this document.

The voice fix-up re-attributes misattributed dialogue speakers with a remote LLM after the user's
manual merge and before casting. It is opt-in and offline-first: without a loaded env file the pass
never runs and the BookNLP analysis is used unchanged. The offline analysis path stays untouched;
corrections live in the app's in-memory analysis and in one provenance rewrite of
`analysis/result.json`.

Sources:

- [LLM voice-fix: provider wire shape and error taxonomy](https://github.com/vadash/StoneText/issues/135), with [provider wire research](https://github.com/vadash/StoneText/blob/research/llm-wire/docs/research/llm-provider-wire.md)
- [LLM voice-fix: assemble and verify provider env](https://github.com/vadash/StoneText/issues/136)
- [LLM voice-fix: prototype the BookNLP payload and narrator rule](https://github.com/vadash/StoneText/issues/137), with [payload findings](https://github.com/vadash/StoneText/blob/research/llm-payload/docs/research/llm-payload.md)
- [LLM voice-fix: run semantics, persistence, and UI surfaces](https://github.com/vadash/StoneText/issues/138)
- Composition ticket: [LLM voice-fix: compose the build-ready spec](https://github.com/vadash/StoneText/issues/139); map: [LLM voice-fix: build-ready spec map](https://github.com/vadash/StoneText/issues/134)

## Position and stage

The fix-up stage is a pipeline stop between Review and Carry-over:
`analysis -> Review (merge) -> fix-up stage -> Carry-over -> Casting -> conversion start`.
Corrections are meaningful only after the manual merge has collapsed split clusters, and casting
must read corrected passage counts, so the stage sits after the merge and before any role is built.

The stage is a full rail stop, not a button: a new `AppScreen` member between `Review` and
`CarryOver` (`src/StoneText.App/ViewModels/MainWindowViewModel.Shell.cs:8-17`), rail label
"Fix-up", with its own content pane, per-block progress, and rail status line alongside the other
stops (`Shell.cs:59-61`). The member also enters the shell's screen-name mapping
(`Shell.cs:257-265`).

Two actions: **Run fix-up** primary; **Skip — keep BookNLP voices** secondary.

**Run fix-up** is enabled when all hold:

- a committed successful analysis exists and analysis is idle;
- the book is unlocked: no conversion checkpoint, run, or unfinished conversion
  (`BookState.RequireUnlocked`, `src/StoneText.App/Workflow/BookState.cs:101-117`; lock precedence
  `BookSnapshot.cs:74-91`);
- at least one LLM entry is loaded;
- no fix-up pass is in flight.

The first two repeat the review-edit gate (`CanEditReview`,
`MainWindowViewModel.cs:228-234`), because a correction is a review write. A staged merge cannot
be pending: leaving Review clears it (`Shell.cs:191-192`; staged state
`MainWindowViewModel.Analysis.cs:366,372`).

Zero entries: the stage auto-passes silently to Carry-over. No prompt, no dialog, no disabled
action; missing configuration is the offline default and never blocks conversion.

During a pass the pane reports block x of y, the corrections applied, and the entry in use; the
rail line reads `Not run`, block progress, `Corrected (<n>)`, `Skipped`, or the named error. A full
pass advances to Carry-over.

**Skip — keep BookNLP voices** records the result as explicitly uncorrected and advances. Casting
then carries one line, `voices: uncorrected (fix-up skipped)`, and nothing else relabels the voices.

Cancel keeps every completed, validated block as a session-memory draft and returns the stage to
idle; a later run in the same session resumes at the first unvalidated block. Cancel is not Skip:
it writes nothing and settles nothing.

An aborted or partial pass never feeds casting or synthesis: mid-pass there is no fallback to
uncorrected BookNLP, and until the stage settles — a full pass, or Skip recording the explicit
uncorrected result — the casting actions and conversion start refuse; screens stay readable and
navigable like every other stop. The stage shows the named error text, and recovery from an abort
is another run or Skip, never a relabelled result.

## LLM entries and the env file

LLM entries live in the repo-root `.env`: one JSON object per line (JSONL), hand-edited,
git-ignored, with a redacted `.env.example` committed as the shape reference (`.gitignore:6-8`).
Line order is failover order.

Seven fields are required on every line: `name`, `type`, `url`, `key`, `model`,
`max_input_tokens`, `max_output_tokens`. `name` is a free label used in logs and error text only.
`type` is `openai` or `anthropic` and is the sole dispatch key — never the model name or the URL.
`url` is the complete POST target and is used verbatim: no path is joined and no
`/chat/completions` is appended, because a full URL selects the endpoint, not the request contract.
`max_input_tokens` and `max_output_tokens` are configuration, never probed or defaulted.

Optional keys follow the seven and take effect only when present:

- `temperature` — number, OpenAI-shape field. Recommended `0.0`.
- `chat_template_kwargs` — object, vendor-specific reasoning control. Recommended
  `{"enable_thinking": false}` for Nemotron-family entries; key names are vendor-specific, so the
  switch is per-entry and never a global default.
- `top_p` is never transmitted; the field is not read even when a line carries it.

Recommended values are `max_input_tokens` `16000` and `max_output_tokens` `8000`.

```json
{"name":"primary","type":"openai","url":"<full endpoint>","key":"<key>","model":"<model id>","max_input_tokens":16000,"max_output_tokens":8000,"temperature":0.0,"chat_template_kwargs":{"enable_thinking":false}}
```

Implementation note: `32000`/`8000` was the verified initial placeholder in the probe batch;
retuning the live entries to `16000` and refreshing the two `.env.example` lines are hand-edits
made with the implementation, not runtime behaviour.

A line missing one of the seven fields, or carrying a `type` other than the two, is malformed:
fields are never defaulted to a guess. Malformed lines are skipped with a warning naming the line;
the remaining entries load normally. Missing file, empty file, whitespace-only file, and zero valid
entries all resolve to the silent offline default: BookNLP-only output, no dialog. This is a
narrow exception to `ConfigStore.Load` (`src/StoneText.App/Persistence/ConfigStore.cs:42`), whose
missing-configuration path otherwise throws `BootstrapFailedException` (`:45-46`).

The app never creates, edits, or rewrites `.env`; every change is a hand-edit.

`build/Invoke-Assemble.ps1` copies a present repo-root `.env` to the bundle root beside
`StoneText.exe` and `config.json`, after the up-to-date and rebuild branches converge (`:111-137`).
A present file replaces an existing bundle-root target in place; an absent file skips silently and
leaves any existing target untouched — nothing ever deletes the target. No marker, cache, or
project file references the env.

## Payload and prompt

Every request carries two message parts: a system prefix that is byte-identical across every block
of the run (it changes only when the user merges characters), and a user block that varies per
block.

### System prefix

Content, in order: the task statement with its format anchor, the roster of current review rows,
and the output rules with the digit-only `code` constraint last.

```
<task>
goal: reattribute dialogue speakers
output: raw json array only [{"i": int passage number, "code": str character id}]
absent key -> unchanged or narration passage
example: [20] speaker=20 "Nonsense." -> omit | [34] speaker=24 "They..." -> {"i": 34, "code": "5"}
</task>
<roster>
id = display_name (aliases: a, b; samples: s1 | s2 | s3)
...
</roster>
<rules>
scope: dialogue passages only
unknown narrator gaps -> never emit
name inside quotes -> listener not speaker
mixed paragraph with dialogue -> speaker from dialogue portion
reply: raw json array only, no prose no fences
code -> roster character id digits only
</rules>
```

- One roster line per current review row: `id = display_name (aliases: a, b; samples: s1 | s2 | s3)`
  from `CharacterReview.CharacterId`, `DisplayName`, `Aliases`, `Samples`
  (`src/StoneText.App/Analysis/AnalysisResult.cs:65`).
- Samples are at most three verbatim BookNLP quote texts, never tokenizer columns; samples are
  attribution evidence, not decoration, so they are not shortened, cleaned, or deduplicated into
  paraphrase.
- The roster reflects the post-merge rows, so ids, display names, and aliases are the ones the user
  settled on in Review; `OriginalIds` never appears.
- The `example:` line is load-bearing. Without it the model rewrites the roster wholesale (tp=1/6
  with fp=10); with it output collapses to sparse corrections (1-6 emitted against 14-34).
- `code -> roster character id digits only` stays in `<rules>`, adjacent to the output statement,
  because the volatile output constraint belongs last.
- Not sent: pronouns (`PronounsByOriginalId`), `PassageCount`, span offsets, `WorkerMeasurements`,
  and every diagnose-only field. Each adds tokens and invites roster-wide rewrites without adding
  attribution evidence.

### User block

- One context line: `<Book title>, Chapter <n>. <chapter title when present>`, from the book title,
  `Chapter.SpinePosition` (`src/StoneText.App/BookProcessing/Chapter.cs:23`), and `Chapter.Title`
  (`Chapter.cs:44`). The title segment is omitted when absent or empty.
- No free-text scene note. No generator exists for one; the prototype's scene note was hand-written
  per chapter and does not generalize.
- Then numbered passages, one per line: `[i] speaker=<id|unknown|narrator> <flattened text>`, with
  `[i]` renumbered from 0 within the block.
- `speaker=narrator` marks a narrator gap; `speaker=unknown` marks a passage whose span is in
  `AnalysisResult.UnknownSpans` (`AnalysisResult.cs:230`); every other passage carries its current
  roster id from `DialoguePassages()` (`AnalysisResult.cs:296`).
- Flattened text is the passage's source slice of `Chapter.Text` with whitespace runs collapsed to
  single spaces, quotes and punctuation untouched, no truncation, no ellipsis.
- Passage order is the source order of dialogue spans and narrator gaps, the same interleaving
  synthesis planning already derives (`src/StoneText.App/Conversion/SynthesisChunk.cs:137`),
  restricted to the block's segments.

### Turn-level passages

Adjacent segments fuse into one passage while exactly one speaker is claimed: a dialogue span
absorbs neighboring narrator gaps carrying its speech tag, pronoun tag, or action beat (roster
name or alias beside a speech/action verb, or a bare pronoun tag naming the same speaker). The
turn cuts at the first competing claim — a turn change, another roster name, or pure scenery.
Span geometry is untouched: each turn carries the anchor of its longest dialogue span, and a
correction binds to that span alone through the existing validator and applier.

Rationale: fewer passages mean fewer attribution decisions and fewer wrong ones. On the
adjudicated fixture (real chapter 243, 12 real BookNLP errors at current turn geometry) turns
fixed the most errors of five probed shapes at the lowest token cost. Rejected alternatives
measured on the same fixture: dense per-passage output (0 fixed — the echo commits instead of
reconsidering), two-call external reasoning (no mean gain at 2.6x tokens), in-JSON Chain-of-Draft
(cheaper but worse net), and dual-send agreement (replies vary entry to entry, so intersection
keeps the drift).

### Full text, always

Every dialogue passage and every narrator gap goes into the block, in order, including
pure-scenery paragraphs. There is no relevance filter and no "narration near dialogue only"
trimming.

Narrator gaps carry the speech-tag anchors (`said his lady`, `replied he:`, `cried his wife`) that
disambiguate the adjacent quotes. Cutting them saved 22% of characters on P&P ch1 (6560 to 5084)
and lost the pass entirely: two cut-arm runs burned the whole output budget as reasoning and
returned `finish:length` with no content, and the anchor-only arm failed the same way. The 22%
saving is not worth a reply that never parses.

### Cache and cost

- The prefix is byte-identical across every block of the run: the rules and roster are book-level.
  Only the user block varies. Cache-break rule: the context line is a user-turn line, never part of
  the system prefix.
- The roster changes only when the user merges characters, so a stage run builds the prefix once
  and reuses it for every block of the run.
- Pricing assumption behind the cache-stable prefix: $0.006 per 1M cached input tokens, $0.3 per 1M
  uncached input tokens, $1.2 per 1M output tokens. Block count is not an optimization target;
  cache-hit ratio is.

### Request assembly

- One request per block: the system prefix as the system message, the context line and numbered
  passages as one user message.
- No conversation state is threaded between blocks. The only text a block inherits from its
  predecessor is the overlap lines, which appear inside its own user block.

### Reply envelope

- Schema rung: `{"corrections": [{"i": int, "code": str}]}`.
- Prompt-only rung: the bare array `[{"i": int, "code": str}]`; this is the form the no-think
  sequential runs returned valid JSON on, 5/5.
- Array of objects, never an `{i: code}` map: strict `json_schema` cannot express dynamic keys.
- An absent key means unchanged or narration; `[]` is a valid, complete answer. An empty array is
  not degenerate output.
- `code` is a string on both rungs; the validator does not accept an integer `code` because a rung
  failed to constrain it.

## Blocking and cuts

### Unit and order

- A block is a contiguous run of the segment sequence within one chapter. Blocks are numbered from
  0 per chapter and never cross a chapter boundary.
- Run order: included chapters in spine order, blocks in source order within a chapter, matching
  the chapter iteration of `SynthesisChunkPlanner.Plan` (`src/StoneText.App/Conversion/SynthesisChunk.cs:62`).
- The first block of a chapter starts at the chapter's first segment, so a chapter that opens with
  narration opens its first block with a narrator passage.
- A chapter with no dialogue passage yields no block: there is nothing to re-attribute, and
  narrator text never carries a correction.
- Sizes are measured on the user block — context line plus numbered passages — excluding overlap
  lines and the system prefix.

### Sizing

- Optimal block size is ~8000 characters, hard maximum 12000 characters. Both numbers are planner
  constants flagged for smoke-time tuning; neither is a runtime setting.
- A block ends at the narrator cut closest to 8000 characters from the block start, provided the
  resulting block stays within 12000.
- A narrator cut is a substantial narrator passage: at least 150 characters, or at least two
  sentences of it. The block ends before that passage; the cut passage opens the next block.
- Never cut at a bare speech tag (`said X`, `replied he:`). Those are anchors and stay glued to
  the quotes they introduce.
- Fallback one: the paragraph break closest to 8000 within the cap, from `Chapter.ParagraphBreaks`
  (`src/StoneText.App/BookProcessing/Chapter.cs:38`).
- Fallback two, last resort: the segment boundary at 12000. This is the only path to a mid-exchange
  split and it exists so a chapter with no legal cut still advances; the block is logged when it
  takes this path.
- No cut lands mid-exchange, and no cut separates a speech tag from its quote, while a narrator cut
  or paragraph break within the cap is available.
- A chapter's final block takes the remainder, whatever its size. Remainders are never merged
  across chapters.

### Overlap

- Each block after the first carries up to three trailing segments of the previous block, in
  source order, numbered `[-3]`, `[-2]`, `[-1]` ahead of its `[0]`.
- Overlap passages are read-only context. Validation rejects any correction addressing a negative
  index, so an overlap passage is never assigned a speaker.
- Overlap exists because the cut was chosen against the previous block's size, not the next
  exchange's needs; the lines at the seam often include the tag that attributes the next block's
  opening quotes.

## Wire shape and request ladder

One `HttpClient` serves every entry, with a thin adapter per `type`. A single OpenAI-compatible
client cannot cover both: it cannot speak native Messages (an OpenAI client appends
`/chat/completions` to a full endpoint), and Anthropic's OpenAI compatibility layer does not
support prompt caching, which the cache-first prefix design depends on.

OpenAI entry (`type: "openai"`):

```json
POST {url}
Authorization: Bearer {key}
Content-Type: application/json

{"model": "{model}",
 "messages": [{"role": "system", "content": "{system prefix}"},
              {"role": "user", "content": "{user block}"}],
 "max_tokens": {max_output_tokens},
 "response_format": {"type": "json_schema",
                     "json_schema": {"name": "voice_corrections", "strict": true, "schema": { }}}}
```

Response read: `choices[0].message.content` or `choices[0].message.refusal`,
`choices[0].finish_reason`, `usage`.

Anthropic entry (`type: "anthropic"`):

```json
POST {url}
x-api-key: {key}
anthropic-version: 2026-10-21
Content-Type: application/json

{"model": "{model}",
 "max_tokens": {max_output_tokens},
 "system": [{"type": "text", "text": "{system prefix}",
             "cache_control": {"type": "ephemeral"}}],
 "messages": [{"role": "user", "content": [{"type": "text", "text": "{user block}"}]}],
 "output_config": {"format": {"type": "json_schema", "schema": { }}, "effort": "low"}}
```

Anthropic requires `max_tokens`; `output_config.format` carries the schema and has no `name` or
`strict` field. Response read: `content[]` text blocks joined, `stop_reason`, `usage` including
`cache_read_input_tokens`. The cache breakpoint sits on the stable system block only. Reported
`usage` is logged for later calibration and drives no decision.

Both strict modes require `additionalProperties: false`, and OpenAI additionally requires every
field to appear in `required`. The corrections payload is therefore an array of
`{"i": integer, "code": string}` objects: a dynamic-key map `{i: code}` cannot be expressed as a
strict schema.

Both shapes are plain JSON POSTs over `System.Net.Http` with `System.Text.Json`; no vendor SDK is
referenced. An Anthropic error carries the envelope
`{"type": "error", "error": {"type": …, "message": …}}`; classification reads the HTTP status plus
the body code, never the message alone except for the schema and `max_tokens` rungs.

The shapes differ in path, auth header, body, and response envelope, so each adapter owns its
serialization, response reading, and error envelope; there is no shared superset DTO.

Per-entry ladder, deterministic:

1. Native `json_schema` / `output_config.format` with the schema sanitized to the strict subset.
2. A 400 whose message names the schema, `response_format`, or `output_config` downgrades the same
   entry once — and so does a degenerate reply on the schema rung, the known failure mode of
   strict output without thinking on this model family. In the downgraded rung the schema is
   described in the prompt and no structured-output field is sent (an OpenAI entry may send
   `{"type": "json_object"}` alongside it). `json_object` alone guarantees valid JSON, not schema
   adherence, so the schema text stays.
3. A second schema 400 ends that entry and moves to the next.

Every attempt on one entry carries the same block and prefix; only the rung changes
(structured-output field removed, or `max_completion_tokens` substituted). The schema is never in
both places at once: rung 1 carries it only in the transport field, rung 2 only in the prompt.
Anthropic has no `json_object` mode, so its downgrade rung is prompt-only. Rung state is per entry
and per block: one entry's downgrade never pre-downgrades another.

An OpenAI 400 naming `max_tokens` triggers one retry of the same entry with
`max_completion_tokens`; that retry is not a transient retry. `max_tokens` stays the default field
name because third-party OpenAI-compatible servers accept it, so the retry covers first-party
reasoning models without model sniffing.

Connect timeout is 15 s and per-attempt timeout 240 s. Each entry carries a budget of at most 2
transient attempts (initial plus one retry, 2 s jittered backoff) and at most 4 HTTP attempts in
total, the extra allowance being the schema and `max_tokens`-field rungs. The 429 wait runs outside
the attempt timeout.

Per request `max_tokens` is the entry's `max_output_tokens` verbatim, never the model maximum;
OpenAI reserves TPM against that value. `temperature` and `chat_template_kwargs` are sent verbatim
whenever the entry carries them; `top_p` is never sent. Thinking is off for every entry: the wire
never sends a thinking-enable field, and the switch is the per-entry `chat_template_kwargs` value.
Requests carry a browser-like `User-Agent`, because the endpoint's Cloudflare edge rejects default
clients.

Transport is strictly sequential: one in-flight request per entry, no fan-out. Requests are
non-streaming and each response body is read whole before validation.

## Reply shape and validation

### Parse

- One regex extraction of the outermost `[...]`, then stdlib `json.loads`. No streaming parser, no
  incremental recovery.
- Both shapes are accepted: the dict envelope under `corrections`, and the bare array.
- Prompt-only replies take the same path; the wire ladder changes the request, never the
  validator.
- A reply that yields no JSON array after extraction is degenerate output, not an item-level
  failure.

### Item classification and drops

Each array element is classified once against the block's own numbering and roster. The table is
the whole rule set.

| Reply item | Outcome |
|---|---|
| keys exactly `{i, code}`, `i` in range, `code` a roster digit string, `code` differs from the current speaker | kept |
| `code` equals the passage's current speaker | no-op drop |
| `code` is a digit string outside the roster | no-op drop |
| `i` is negative | no-op drop |
| `i` addresses a `speaker=narrator` segment | drop |
| keys wrong, `i` not an integer, `i` out of range, `code` not a string, non-object element | invalid drop |
| no parseable array, empty content, `finish:length`, or every item invalid | degenerate output |

- `i` is an integer in `[0, n)`; a numeric string, a float, or a bool is not an integer.
- `code` is checked against the roster sent in the block's prefix; nothing else distinguishes a
  legal id.
- Never coerce: no integer-to-string conversion, no whitespace trimming, no display-name or alias
  resolution into an id. `code: 20` and `code: null` are the observed prompt-only defects and both
  drop.
- Items apply in reply order; a repeated `i` keeps the later item.
- Every drop writes one log line naming the block, `i`, class, and reason. A drop never fails the
  block.
- No-ops are expected rather than defects. `{"i": 20, "code": "20"}` against `[20] speaker=20` is
  the model restating its input, and a wrong-cluster code that lands on a well-formed roster id is
  filtered by the membership gate and the block size, not by retry.
- A narrator-indexed item drops because narrator segments are not speakers; the pass never turns
  narration into dialogue.
- Item drops never fail a block on their own. A reply made only of no-ops yields zero corrections
  and is a valid block; a reply made only of invalid items is degenerate.

### Degenerate output

- A degenerate reply routes per the wire ladder: on the schema rung it fails that rung and the
  same entry downgrades to prompt-only; on the prompt-only rung it takes one fresh-sample retry
  against the same entry, then the next entry. Partial trust, repair, and truncation-tolerant
  parsing never happen.
- Truncated `code` values (a `code` cut into `}], ...`), `</think`-style leaks, and stray prose
  around the JSON classify as degenerate rather than as item drops: the reply is not a correction
  set at all, and its drop count is meaningless.
- Strict-schema truncation is the schema rung's known failure mode without thinking (4/10 clean);
  validation is what makes both rungs equally safe to attempt, not a reason to skip either.
- The validator is stdlib `json` plus the extraction regex, on the order of 20 lines, with no
  repair library and no third-party dependency. Rationale: the 24-reply failure census found zero
  unparseable replies and two malformed items, both from prompt-only mode, so item drops cover the
  observed defect space and a repair library only launders bad output.

## Failover and error taxonomy

Entries are tried in env line order. Any entry error moves to the next entry; a block is atomic, so
failover replays the whole block on the next entry and never resumes mid-block. A 429 carrying
`Retry-After` of at most 120 s waits the header value plus 1 s and retries the same entry; a longer
deadline parks that entry until it expires and moves on, so one entry's deadline never holds the
pass or the block.

When every entry is exhausted on retryable classes, the stage shows a visible 10-minute countdown,
then resets per-entry budgets and replays the ordered list from entry 1. The countdown begins only
after the last entry's budget is spent, never between entries. It is cancellable instantly. An
abort ends the pass with a named error, and no correction from an incomplete pass reaches the
result.

| Condition | Action |
|---|---|
| 401, 403 (auth/permission) | Next entry. All entries auth-fail → Abort |
| 404 (wrong URL/path or unknown model) | Next entry. All → Abort |
| 400 `invalid_request_error`, unclassified | Next entry (repeating cannot fix it); all → Abort |
| 400 naming the schema / `response_format` / `output_config` | Schema-rung downgrade on the same entry (once) |
| 400 naming `max_tokens` / `max_completion_tokens` (OpenAI entries) | Retry same entry once with the other field name |
| 400 `context_length_exceeded`, Anthropic "prompt is too long", or `stop_reason: "model_context_window_exceeded"` | Next entry (larger configured window may fit); all → Abort |
| 413 `request_too_large` (Anthropic) or equivalent body-size reject | Next entry; all → Abort |
| 429 with `Retry-After` | Wait header + jitter, retry same entry; if > 120 s park entry and go next |
| 429 without `Retry-After`, body code is spend/credit/quota (`credit_balance_exhausted`, `organization_spend_limit_exceeded`, `project_spend_limit_exceeded`, `organization_usage_limit_exceeded`, Anthropic `details.error_code: enforced_spend_limit_reached`) | Abort — retrying cannot restore access |
| 429 without `Retry-After`, otherwise | 2 s jittered wait, one retry; then next entry |
| 500, 502, 503, 504; Anthropic 529 `overloaded_error` | One retry after 2 s + jitter, then next entry |
| Transport: DNS, connect, reset, timeout | One retry, then next entry |
| Empty content, invalid JSON, garbled items, truncation, `finish_reason: "length"`, `stop_reason: "max_tokens"` | Schema rung: the rung failed — one same-entry downgrade to prompt-only. Prompt-only rung: one fresh-sample retry on the same entry, then next entry |
| Refusal (`message.refusal`, `stop_reason: "refusal"`), `finish_reason: "content_filter"` | Next entry, no retry |
| All entries exhausted on retryable classes | Sleep 10 min, reset budgets, replay list |
| User cancel | Abort immediately |
| Local IO/serialization/env parse | Abort |

Abort classes, each surfacing a named error with no silent fallback to uncorrected BookNLP
mid-run: billing, spend, and quota codes; context-length rejections (`context_length_exceeded`,
prompt-too-long, `model_context_window_exceeded`) when every entry rejects; user cancel; local I/O
or configuration faults. The error names the failing entry and its condition, which is what `name`
exists for.

The split is deliberate: next-entry covers deterministic per-entry faults (credentials, URL, model,
request rejection) and content refusal; the 10-minute sleep covers only exhausted transient and
rate-limit capacity; abort covers actionable configuration and billing faults. Only retryable
exhaustion reaches the replay path, so an ordered list of deterministically failing entries aborts
without sleeping.

One clause was narrowed during composition: `finish_reason: "length"` is a degenerate reply routed
by the ladder, not an abort — the output cap never bound a real reply (observed maximum 438 output
tokens against the cap of 8000), and truncation is the strict-schema rung's known no-think failure
mode.

Every condition maps to exactly one action; no entry repeats a rung except through the downgrade
and field-name rows above. Attempt counters and parked deadlines are scoped to one pass and cleared
only by the replay.

## Persistence and corrections

Corrections only re-attribute existing dialogue passages among roster character ids. They never
move a span boundary, never split or extend a span, and never turn narration into dialogue; an
unattributed passage (`speaker=unknown`, held in `UnknownSpans`,
`src/StoneText.App/Analysis/AnalysisResult.cs:230`) may be assigned to a roster id. Span geometry
is the synthesis planner's input and its guard refuses out-of-range and overlapping spans
(`src/StoneText.App/Conversion/SynthesisChunk.cs:178-194`), so reassignment is the only mutation
the fix-up makes.

The passage sequence is `AnalysisResult.DialoguePassages()` (`AnalysisResult.cs:296`): one ordered
`DialoguePassage(SourceSpan, string? CharacterId)` (`:192`) per attributed span carrying its row's
id, plus one per unknown span carrying null. Each validated block binds its accepted items to that
sequence as the block lands; every `{i, code}` resolves from the block's renumbered index to a span
and a target roster id. Overlap entries carry negative indices and are read-only, so a correction
naming a negative index is dropped. Passage counts and ranking are recomputed once at pass
completion, so the review order does not churn between blocks.

At full-pass completion the corrections apply in one update:

- a corrected span moves into the target row's `Spans` and out of the source row; an assigned
  unknown span also leaves `UnknownSpans`;
- `PassageCount` becomes the row's span count, derived rather than incremented — the same counting
  the merge path reaches by summing members
  (`src/StoneText.App/Workflow/BookWorkflow.Analysis.cs:357-368`), because a span is one passage;
- rows and the unknown list are rebuilt together — the `WithCharacters()` path
  (`AnalysisResult.cs:311`) with a shrunken `UnknownSpans` — and the result re-ranks through
  `Ranked` (`:238-243`);
- the row roster is unchanged; `OriginalIds` (`:72`), aliases, samples, pronoun evidence, and
  casting overrides keep exactly the values the merge left;
- cast-layer assignments and their role keys are untouched, so no voice moves because a passage
  moved.

Casting reads the corrected counts when it builds roles: `CastRolesCore` copies `PassageCount` from
the current rows at read time (`src/StoneText.App/Workflow/BookWorkflow.Cast.cs:298-320`), and
casting is reached only after the pass settles. No separate propagation step exists.

At full-pass completion, and only then, the pass performs one atomic in-place rewrite of
`analysis/result.json` (path from `ConversionWorkTree.Analysis`,
`src/StoneText.App/Workspace/ConversionWorkTree.cs:64-67`) through `AtomicFile.WriteAllBytesAtomic`
with overwrite (`src/StoneText.App/Persistence/AtomicFile.cs:21-36`; `Replace` at `:19`). The
bytes use the same shape the loader reads — snake_case properties, `characters`, `measurements`,
`unknown_spans` (`AnalysisResult.cs:202-207,249,314-323`) — with corrected span ownership and
assigned spans removed from `unknown_spans`. Coordinates and per-chapter span order are preserved,
so the file stays ordered and non-overlapping.

Conversion plans its chunk stream from the live analysis
(`src/StoneText.App/Workflow/BookWorkflow.Conversion.cs:122-123`), and `OrderedSegments` reads each
passage's `CharacterId` (`SynthesisChunk.cs:137-166`): a correction changes the voice of that
segment and nothing about its text or boundaries.

The rewrite is provenance only. The app reads `analysis/result.json` exactly once, as analysis
returns (`src/StoneText.App/Analysis/BookNlpAnalyzer.cs:30`), and never again; restart and resume
read the snapshot and the recovery ledger (`ConversionWorkTree.cs:70-73`;
`BookWorkflow.Conversion.cs:228`), never the analysis file. Cancel and abort write nothing: no
rewrite, no snapshot, no recovery entry.

The draft is session-memory only — analysis and merge state are memory-only before conversion
start, nothing about the fix-up survives a restart, and a restart re-runs analysis, so no on-disk
draft format exists.

The conversion snapshot gains one additive optional field, absent-tolerant like the earlier
additions (`src/StoneText.App/Conversion/ConversionSnapshot.cs:14-17`) and requiring no schema bump
(`CurrentSchemaVersion` stays 7, `:33`):

- `status`: `applied` or `skipped`
- `entry_name`: the label of the entry that completed the pass; empty after a skip
- `blocks`: blocks planned by the completed pass; 0 after a skip
- `corrections`: accepted corrections applied; 0 after a skip

`ConversionSnapshot.Create` (`:53`) writes the `voice_fix` record while it freezes the corrected
analysis and the planned chunk stream at conversion start
(`BookWorkflow.Conversion.cs:89,131-148`), so the checkpoint and the audio cannot disagree about
which passages were corrected.

The book locks when the checkpoint lands, so there is no post-snapshot fix-up re-entry: after that
point the choices are resume (`BookWorkflow.Conversion.cs:228`) or discard
(`src/StoneText.App/Workflow/BookWorkflow.Recovery.cs:24-41`).

## Settings probe

`Test LLM` sits with the configuration-file actions on the Settings screen. It proves the
env-loaded entry, endpoint, key, and model answer, not the book.

The action follows the processed-preview runner shape: the view model exposes an injected async
delegate (`PreviewRunner`, `src/StoneText.App/ViewModels/SettingsViewModel.cs:252-260`) wired by
the composition root (`src/StoneText.App/MainWindow.xaml.cs:68-69`), so transport never lives in
the view model. `Test LLM` is the same pattern: an injected probe delegate and a command beside
`PreviewAudioProcessingCommand` (`SettingsViewModel.cs:262`); setting the delegate invalidates
command requery, as the preview runner does (`:256-259`). The button is disabled while a probe runs
and when no delegate is bound.

The probe sends one tiny request through the first valid LLM entry only: a fixed two-passage
numbered block with a two-id roster, built by the pass's own request builder (system prefix, user
block, thinking switch, temperature, `max_tokens` = the entry's `max_output_tokens`). The
same-entry schema downgrade applies; any other failure is reported, never failed over to another
entry.

Success writes one `StatusText` line (`SettingsViewModel.cs:231-235`) with the word `ok`, wall
latency, token counts from `usage`, and the model name the response reports; upstream may return a
rewritten name, so the configured string is not repeated. Shape:
`LLM ok — 812 ms — 37 in / 24 out — private/nvidia/nemotron-3.5-super-120b-a12b`.

Failure writes the named error verbatim on the same line through the Settings failure path (`Fail`,
`SettingsViewModel.cs:377-381`), so the window's failure listener sees it like any other Settings
failure.

The probe has no other side effect: it never writes `config.json` or `.env`, never reads or mutates
the analysis, the draft, the snapshot, or the cast, and it leaves the book untouched.

## Out of scope

Ruled beyond this spec:

- Implementation of the fix-up itself — this document hands off; no code is part of the map.
- Full edgetts 3-stage parity: separate extract/merge/assign stages, voting, per-stage profiles,
  temperature sweeps.
- Merge undo or split, character renames, character create or delete.
- Narrator/dialogue boundary redraw: corrections re-attribute existing dialogue passages only.
- App-written env files, cloud key storage, per-effect tuning, and any network use beyond the
  voice fix-up's LLM calls.

## Implementation notes

These land with the code, not at runtime.

- **Env retune.** Live `.env` lines move to `max_input_tokens` 16000 and `max_output_tokens` 8000,
  and gain the per-entry optional keys `temperature: 0.0` and
  `chat_template_kwargs: {"enable_thinking": false}`. `.env.example`'s two redacted lines are
  refreshed to the same shape. All hand-edits.
- **Assemble copy.** After the up-to-date and rebuild branches converge
  (`build/Invoke-Assemble.ps1:111-137`, past the copy block at `:120-128`), a present repo-root
  `.env` is copied to the bundle root beside `StoneText.exe` and `config.json`, replacing an
  existing bundle-root target in place; an absent file skips silently and leaves any existing
  target untouched. No marker, cache, or project file names the env.
- **Tuning constants.** The block target 8000 characters, the hard cap 12000 characters, and the
  overlap width 3 segments are each a single named constant and the only smoke-time tuning points.
  Retuning one changes no prompt, schema, wire shape, or snapshot field. The output cap of 8000
  tokens is never tuned down.
- **Overlap smoke step.** The prototype left the live overlap test open: whether the trailing
  3-segment overlap improves recall without adding false positives. The smoke run uses one live
  chapter with a known split cluster; pass means every emitted correction names a non-negative
  index and block boundaries land on narrator cuts. A miss retunes the overlap constant, nothing
- **Real-book fixture.** `tests/fixtures/real-book-243/` holds a single-chapter EPUB from a
  private book, its quote-by-quote hand adjudication, and the run doc. The manual probe test
  (`Tier=Slow`, skips unless `STONETEXT_RUN_REAL_BOOK_243=1`) scores BookNLP and the fix-up
  against it: 43 scored segments, 12 real errors at current turn geometry. Training chapters
  `real-book-243` and `archmage-158` iterate prompts; `skypride-051` is the held-out control
  and proves a landed shape once. Success is fixed-minus-regressed per 100 errors with
  regressed capped at one third of fixed ([ADR-0070](docs/adr/0070-voice-fix-up-success-is-net-with-a-regression-cap.md)).
