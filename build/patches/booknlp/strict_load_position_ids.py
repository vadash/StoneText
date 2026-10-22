"""Owned narrow BookNLP compatibility patch: strict checkpoint loading under torch 2.x.

BookNLP loads each component's full state dict with strict ``load_state_dict`` (the wanted
behavior). The pretrained checkpoints still contain the ``bert.embeddings.position_ids`` buffer,
which transformers >= 4.31 registers as non-persistent, so the freshly constructed models no
longer carry that key and a strict load raises on it. This patch drops exactly that one obsolete
buffer key before each of the three load sites; strict loading of every real weight stays on.

The patch fails loudly unless each target snippet matches exactly once.
"""

FILE_SNIPPETS = [
    (
        "booknlp/english/entity_tagger.py",
        "self.model.load_state_dict(torch.load(model_file, map_location=device))",
        '''state_dict = torch.load(model_file, map_location=device)
		# StoneText owned patch (build/patches/booknlp): drop the obsolete non-persistent
		# position_ids buffer the checkpoint still carries; strict loading of all real
		# weights is unchanged.
		state_dict = {k: v for k, v in state_dict.items() if k != "bert.embeddings.position_ids"}
		self.model.load_state_dict(state_dict)''',
    ),
    (
        "booknlp/english/bert_qa.py",
        "self.model.load_state_dict(torch.load(modelFile, map_location=device))",
        '''state_dict = torch.load(modelFile, map_location=device)
		# StoneText owned patch (build/patches/booknlp): drop the obsolete non-persistent
		# position_ids buffer the checkpoint still carries; strict loading of all real
		# weights is unchanged.
		state_dict = {k: v for k, v in state_dict.items() if k != "bert.embeddings.position_ids"}
		self.model.load_state_dict(state_dict)''',
    ),
    (
        "booknlp/english/litbank_coref.py",
        "self.model.load_state_dict(torch.load(modelFile, map_location=device))",
        '''state_dict = torch.load(modelFile, map_location=device)
		# StoneText owned patch (build/patches/booknlp): drop the obsolete non-persistent
		# position_ids buffer the checkpoint still carries; strict loading of all real
		# weights is unchanged.
		state_dict = {k: v for k, v in state_dict.items() if k != "bert.embeddings.position_ids"}
		self.model.load_state_dict(state_dict)''',
    ),
]


def apply(vendor_root):
    from pathlib import Path

    vendor_root = Path(vendor_root)
    applied = []
    for relative, old, new in FILE_SNIPPETS:
        path = vendor_root / relative
        text = path.read_text(encoding="utf-8")
        if new in text:
            applied.append(relative + " (already applied)")
            continue
        count = text.count(old)
        if count != 1:
            raise RuntimeError(f"patch target matched {count} times (expected 1): {path}")
        path.write_text(text.replace(old, new), encoding="utf-8")
        applied.append(relative)
    return applied
