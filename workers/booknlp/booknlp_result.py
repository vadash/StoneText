"""Normalize raw BookNLP output into the StoneText analysis result.

Pure stdlib over the files BookNLP wrote: ``book.tokens`` (character offsets of every token in
the concatenated input text), ``book.quotes`` (one line per quotation record; ``char_id`` is the
coref cluster the passage was attributed to, the literal string ``None`` marks unattributed) and
``book.book`` (characters with mention statistics; ``count`` there is a mention count and is
never used as a dialogue count).

One quotation record equals one dialogue passage regardless of its word count. Characters rank by
descending attributed passage count; ties break on the stable cluster id. Passages map back to
included chapters by character offset; span offsets are UTF-16 code units relative to that
chapter's own text so C# substring arithmetic works directly.
"""

import bisect
import json
import os
from collections import Counter, defaultdict

CHAPTER_SEPARATOR = "\n\n"
UNATTRIBUTED = "None"
MAX_ALIASES = 8
MAX_SAMPLES = 3


class NormalizationError(Exception):
    pass


def _identity_key(character):
    """Rank key: descending passage count, then numeric identity ascending, then the id string.

    BookNLP cluster ids are numbers, so ties must break numerically (8 before 23 before 31),
    never lexicographically; non-numeric ids sort after every numeric one, then ordinally.
    """
    char_id = character["character_id"]
    try:
        numeric = int(char_id)
    except ValueError:
        return (1, 0, char_id)
    return (0, numeric, "")


def _iter_rows(path):
    """Yield tab-split TSV rows in file order, skipping blank lines and the header."""
    with open(path, encoding="utf-8") as stream:
        header = True
        for line in stream:
            if not line.strip():
                continue
            if header:
                header = False
                continue
            yield line.rstrip("\n").split("\t")


def _iter_quotes(quotes_path):
    """Yield each quotation record row in file order."""
    yield from _iter_rows(quotes_path)


def _token_offsets(tokens_path):
    """token_id within document -> (start_char, end_char_exclusive) in code points."""
    offsets = {}
    for row in _iter_rows(tokens_path):
        if len(row) < 8:
            raise NormalizationError("tokens row with %d columns: %r" % (len(row), row))
        token_id = int(row[3])
        offsets[token_id] = (int(row[6]), int(row[7]))
    if not offsets:
        raise NormalizationError("no tokens in %s" % tokens_path)
    return offsets


def _utf16_positions(text):
    """Indexes of astral code points; the converter adds one UTF-16 unit per occurrence."""
    return [index for index, character in enumerate(text) if ord(character) > 0xFFFF]


def _chapter_index(boundaries, offset, starts=None):
    if starts is None:
        starts = [start for start, _ in boundaries]
    index = bisect.bisect_right(starts, offset) - 1
    if index >= 0 and offset < boundaries[index][1]:
        return index
    return None


def _span_dict(index, quote_start, quote_end, chapters, boundaries, converters, token_offsets, starts=None):
    """The chapter-local UTF-16 span dict for one quotation record row, plus the chapter's
    local code-point range for sampling."""
    start = token_offsets[int(quote_start)][0]
    end = token_offsets[int(quote_end)][1]
    chapter_index = _chapter_index(boundaries, start, starts)
    if chapter_index is None:
        raise NormalizationError("quotation record %d spans outside one chapter: %d-%d" % (index, start, end))
    if end > boundaries[chapter_index][1]:
        end = boundaries[chapter_index][1]
    chapter = chapters[chapter_index]
    local_start = start - boundaries[chapter_index][0]
    local_end = end - boundaries[chapter_index][0]
    span = {
        "spine_index": chapter["spine_index"],
        "char_start": converters[chapter_index](local_start),
        "char_end": converters[chapter_index](local_end),
    }
    return span, chapter_index, local_start, local_end


def build_result(input_path, output_dir, book_id):
    with open(input_path, encoding="utf-8") as stream:
        chapters = json.load(stream)["chapters"]

    texts = [chapter["text"] for chapter in chapters]
    boundaries = []
    cursor = 0
    for text in texts:
        start = cursor
        cursor += len(text)
        boundaries.append((start, cursor))
        cursor += len(CHAPTER_SEPARATOR)

    starts = [start for start, _ in boundaries]
    tokens_path = os.path.join(output_dir, "%s.tokens" % book_id)
    quotes_path = os.path.join(output_dir, "%s.quotes" % book_id)
    book_path = os.path.join(output_dir, "%s.book" % book_id)
    token_offsets = _token_offsets(tokens_path)

    # converters[chapter] maps a code point offset to UTF-16 units within that chapter's text.
    converters = []
    for text in texts:
        positions = _utf16_positions(text)

        def convert(code_point_offset, positions=positions):
            return code_point_offset + bisect.bisect_left(positions, code_point_offset)

        converters.append(convert)

    passage_counts = Counter()
    spans = defaultdict(list)
    samples = defaultdict(list)
    unknown_spans = []
    for index, row in enumerate(_iter_quotes(quotes_path), start=1):
        if len(row) < 7:
            raise NormalizationError("quotes row with %d columns: %r" % (len(row), row))
        char_id = row[5]
        try:
            quote_start = int(row[0])
            quote_end = int(row[1])
        except ValueError:
            continue
        if quote_start not in token_offsets or quote_end not in token_offsets:
            continue
        span, chapter_index, local_start, local_end = _span_dict(
            index, quote_start, quote_end, chapters, boundaries, converters, token_offsets, starts)
        if char_id == UNATTRIBUTED:
            # Unattributed dialogue still occupies a dialogue turn for proximity casting, so
            # its span is collected under the top-level unknown_spans list. It never becomes
            # a character: no passage count, aliases, or samples.
            unknown_spans.append(span)
            continue
        passage_counts[char_id] += 1
        spans[char_id].append(span)
        if len(samples[char_id]) < MAX_SAMPLES:
            # The sample is the exact source text of the mapped span, never the tokenizer's
            # re-spaced quote column: readers see the book's own characters and spacing.
            samples[char_id].append(texts[chapter_index][local_start:local_end])

    names = {}
    if os.path.isfile(book_path):
        with open(book_path, encoding="utf-8") as stream:
            for character in json.load(stream).get("characters", []):
                names[str(character["id"])] = character.get("mentions", {})

    characters = []
    for char_id, count in passage_counts.items():
        mentions = names.get(char_id, {})
        proper = [entry["n"] for entry in mentions.get("proper", [])]
        common = [entry["n"] for entry in mentions.get("common", [])]
        # Raw referential pronoun counts, summed per surface form. The g classifier stays
        # dropped: C# derives suggestions from these counts only, never from a gender label.
        pronouns = Counter()
        for entry in mentions.get("pronoun", []):
            pronouns[entry["n"]] += entry["c"]
        display = proper[0] if proper else (common[0] if common else "Unknown (%s)" % char_id)
        aliases = (proper[1:] if proper else common[1:])[:MAX_ALIASES]
        characters.append({
            "character_id": char_id,
            "display_name": display,
            "passage_count": count,
            "aliases": aliases,
            "samples": samples.get(char_id, []),
            "spans": spans.get(char_id, []),
            "pronouns": {name: pronouns[name] for name in sorted(pronouns)},
        })

    characters.sort(key=_identity_key)
    return {"protocol_version": 1, "characters": characters, "unknown_spans": unknown_spans}
