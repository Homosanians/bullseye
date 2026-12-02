"""Smart search's model files, made from the comparison's fp32 exports of each model's two towers.

python smart_search.py text <tokenizer.json> <text.onnx> <out.onnx> <table> [--trim]
    The SigLIP 2 text tower with its vocabulary table shrunk: <table> is fp32, fp16 or int8 (per-row scales); --trim keeps
    only the tokens a lower-case English or Russian sentence can reach, so the table is smaller (see TRIM below). Ids stay the tokenizer's own:
    a trimmed graph maps them to its rows itself, an unreachable one to <unk>. The tokenizer goes into the file's metadata
    (bullseye.tokenizer), so the product needs no second file.
python smart_search.py clip-text <text.onnx> <out.onnx>
    MobileCLIP2-S0's text tower as it is, with its CLIP BPE tokenizer in its metadata.
python smart_search.py image <image.onnx> <out.onnx> <text.onnx> [siglip|clip]
    The image tower as it is, with the zero-shot colour prompts' vectors of its own text tower in its metadata
    (bullseye.prompts), so the image family never loads the text tower.

Runs in bullseye-dev/modelexport with the spike's Python libraries (open_clip) on EXTRA_PATH. Nothing is downloaded.
"""
import gzip, json, os, string, sys

for _p in filter(None, os.environ.get("EXTRA_PATH", "").split(os.pathsep)):
    sys.path.insert(0, _p)
import numpy as np
import onnx
from onnx import TensorProto, helper, numpy_helper

SPACE = "▁"
# TRIM: the characters a lower-case English or Russian sentence is made of, typographic punctuation included (a phone's smart
# quotes and apostrophe, guillemets, dashes, the ellipsis, the numero sign, a no-break space). Every piece made only of them is
# kept, with every merge that makes one; the 256 byte pieces and the special pieces are kept too. Any other character falls back
# to its bytes. Nothing is folded to ASCII: the upstream tokenizer's ids are the reference.
TYPOGRAPHY = set("«»—–‐‑−…№’‘‚“”„ ")
TRIM = set(SPACE) | set(string.ascii_lowercase) | set(string.digits) | set(string.punctuation) | TYPOGRAPHY \
    | {chr(c) for c in range(0x430, 0x450)} | {"ё", "і", "ї", "є", "ґ", "ў"}
SPECIAL = ("<pad>", "<eos>", "<bos>", "<unk>")

# The shipped colours and the zero-shot prompts measured when the models were chosen: one sentence per value, the best cosine wins.
COLOURS = ["black", "white", "grey", "red", "orange", "yellow", "green", "blue", "purple", "pink", "brown", "beige"]
PROMPTS = {
    "upper_color": ("person", "a photo of a person wearing a {} top"),
    "lower_color": ("person", "a photo of a person wearing {} trousers"),
    "color": ("vehicle", "a photo of a {} vehicle"),
}
# The rule measured then: cosine x 100 (CLIP's logit scale), then a softmax over the attribute's values.
PROMPT_SCALE = 100.0


def table_gather(model, rows):
    """The vocabulary table (the one initializer of <rows> rows) and the one Gather that reads it."""
    inits = {i.name: i for i in model.graph.initializer}
    tables = [i for i in model.graph.initializer if len(i.dims) == 2 and i.dims[0] == rows]
    if len(tables) != 1:
        raise SystemExit(f"expected one table of {rows} rows, found {len(tables)}")
    table = tables[0]
    users = [n for n in model.graph.node if table.name in n.input]
    if len(users) != 1 or users[0].op_type != "Gather" or users[0].input[0] != table.name:
        raise SystemExit(f"the table {table.name} is read by {[(n.op_type, n.name) for n in users]}, not by one Gather alone")
    return table, users[0], inits


def tokenizer_of(path):
    t = json.load(open(path, encoding="utf-8"))
    m = t["model"]
    if m["type"] != "BPE" or not m.get("byte_fallback"):
        raise SystemExit("not a byte-fallback BPE tokenizer")
    merges = [tuple(x) if isinstance(x, list) else tuple(x.split(" ", 1)) for x in m["merges"]]
    return m["vocab"], merges


def text(argv):
    tok_path, src, out, kind = argv[:4]
    trim = "--trim" in argv
    vocab, merges = tokenizer_of(tok_path)
    model = onnx.load(src)
    table, gather, _ = table_gather(model, len(vocab))
    weights = numpy_helper.to_array(table).astype(np.float32)
    keep = sorted(i for p, i in vocab.items() if p in SPECIAL or (p.startswith("<0x") and len(p) == 6) or all(ch in TRIM for ch in p)) \
        if trim else list(range(len(vocab)))
    if trim:
        row = np.full(len(vocab), keep.index(vocab["<unk>"]), np.int64)
        row[keep] = np.arange(len(keep))
        kept = set(keep)
        pieces = {p: i for p, i in vocab.items() if i in kept}
        merges = [(a, b) for a, b in merges if (a + b) in pieces and a in pieces and b in pieces]
    else:
        pieces = dict(vocab)
    rows = weights[keep]
    ids = gather.input[1]
    nodes = []
    if trim:
        model.graph.initializer.append(numpy_helper.from_array(row, "bullseye_rows"))
        nodes.append(helper.make_node("Gather", ["bullseye_rows", ids], ["bullseye_ids"], name="bullseye_rows_of_ids"))
        ids = "bullseye_ids"
    out_name = gather.output[0]
    if kind == "fp32":
        model.graph.initializer.append(numpy_helper.from_array(rows, "bullseye_table"))
        nodes.append(helper.make_node("Gather", ["bullseye_table", ids], [out_name], name="bullseye_table_gather"))
    elif kind == "fp16":
        model.graph.initializer.append(numpy_helper.from_array(rows.astype(np.float16), "bullseye_table"))
        nodes.append(helper.make_node("Gather", ["bullseye_table", ids], ["bullseye_half"], name="bullseye_table_gather"))
        nodes.append(helper.make_node("Cast", ["bullseye_half"], [out_name], to=TensorProto.FLOAT, name="bullseye_table_cast"))
    elif kind == "int8":
        scale = np.maximum(np.abs(rows).max(axis=1, keepdims=True), 1e-12) / 127.0
        q = np.clip(np.rint(rows / scale), -127, 127).astype(np.int8)
        model.graph.initializer.append(numpy_helper.from_array(q, "bullseye_table"))
        model.graph.initializer.append(numpy_helper.from_array(scale.astype(np.float32), "bullseye_scales"))
        nodes += [
            helper.make_node("Gather", ["bullseye_table", ids], ["bullseye_q"], name="bullseye_table_gather"),
            helper.make_node("Cast", ["bullseye_q"], ["bullseye_qf"], to=TensorProto.FLOAT, name="bullseye_table_cast"),
            helper.make_node("Gather", ["bullseye_scales", ids], ["bullseye_s"], name="bullseye_scale_gather"),
            helper.make_node("Mul", ["bullseye_qf", "bullseye_s"], [out_name], name="bullseye_table_scale"),
        ]
    else:
        raise SystemExit(f"unknown table {kind}")
    at = list(model.graph.node).index(gather)
    model.graph.node.remove(gather)
    for n in reversed(nodes):
        model.graph.node.insert(at, n)
    model.graph.initializer.remove(table)
    meta = {
        "kind": "sentencepiece-bpe", "lower": True, "length": 64, "pad": vocab["<pad>"], "eos": vocab["<eos>"], "unk": vocab["<unk>"],
        "space": SPACE, "vocab": pieces, "merges": [[a, b] for a, b in merges],
    }
    set_meta(model, "bullseye.tokenizer", meta)
    onnx.checker.check_model(model)
    onnx.save(model, out)
    print(f"text {os.path.basename(out)}: {len(keep)} of {len(vocab)} rows, table {kind}, {len(merges)} merges, {os.path.getsize(out) / 2**20:.1f} MiB")


def clip_text(argv):
    src, out = argv[:2]
    import open_clip.tokenizer as T
    lines = gzip.open(T.default_bpe()).read().decode("utf-8").split("\n")[1:49152 - 256 - 2 + 1]
    merges = [tuple(line.split()) for line in lines]
    encoder = T.bytes_to_unicode()
    units = list(encoder.values())  # open_clip's own order of the vocabulary's first pieces
    words = units + [u + "</w>" for u in units] + ["".join(m) for m in merges] + ["<start_of_text>", "<end_of_text>"]
    vocab = {w: i for i, w in enumerate(words)}
    model = onnx.load(src)
    meta = {
        "kind": "clip-bpe", "lower": True, "length": 77, "pad": 0, "sot": vocab["<start_of_text>"], "eot": vocab["<end_of_text>"],
        "bytes": [encoder[b] for b in range(256)], "vocab": vocab, "merges": [list(m) for m in merges],
    }
    set_meta(model, "bullseye.tokenizer", meta)
    onnx.save(model, out)
    print(f"clip text {os.path.basename(out)}: {len(vocab)} pieces, {len(merges)} merges, {os.path.getsize(out) / 2**20:.1f} MiB")


def set_meta(model, key, value):
    for p in list(model.metadata_props):
        if p.key == key:
            model.metadata_props.remove(p)
    model.metadata_props.append(onnx.StringStringEntryProto(key=key, value=json.dumps(value, ensure_ascii=False, separators=(",", ":"))))


def text_vectors(text_onnx, sentences, kind):
    import onnxruntime as ort
    s = ort.InferenceSession(text_onnx, providers=["CPUExecutionProvider"])
    if kind == "siglip":
        from transformers import AutoTokenizer
        tok = AutoTokenizer.from_pretrained("google/siglip2-base-patch16-224")
        e = tok([x.lower() for x in sentences], padding="max_length", truncation=True, max_length=64, return_tensors="np")
        ids = e["input_ids"].astype(np.int64)
    else:
        import open_clip
        ids = open_clip.get_tokenizer("MobileCLIP2-S0")(sentences).numpy().astype(np.int64)
    names = {i.name for i in s.get_inputs()}  # an export may have dropped an attention mask it never reads
    feed = {k: v for k, v in {"input_ids": ids, "attention_mask": np.ones_like(ids)}.items() if k in names}
    v = s.run(None, feed)[0].astype(np.float32)
    return v / np.linalg.norm(v, axis=1, keepdims=True)


def image(argv):
    src, out, text_onnx = argv[:3]
    kind = argv[3] if len(argv) > 3 else "siglip"
    attributes = {}
    for attribute, (label, prompt) in PROMPTS.items():
        v = text_vectors(text_onnx, [prompt.format(c) for c in COLOURS], kind)
        attributes[attribute] = {"label": label, "prompt": prompt, "values": {c: [round(float(x), 6) for x in v[i]] for i, c in enumerate(COLOURS)}}
    model = onnx.load(src)
    set_meta(model, "bullseye.prompts", {"scale": PROMPT_SCALE, "attributes": attributes})
    onnx.save(model, out)
    print(f"image {os.path.basename(out)}: {sum(len(a['values']) for a in attributes.values())} prompt vectors, {os.path.getsize(out) / 2**20:.1f} MiB")


def ids(argv):
    """The tokenizer's ids of each sentence, for the product's parity test."""
    kind, sentences = argv[0], argv[1:]
    if kind == "siglip":
        from transformers import AutoTokenizer
        tok = AutoTokenizer.from_pretrained("google/siglip2-base-patch16-224")
        e = tok([x.lower() for x in sentences], padding="max_length", truncation=True, max_length=64, return_tensors="np")["input_ids"]
    else:
        import open_clip
        e = open_clip.get_tokenizer("MobileCLIP2-S0")(sentences).numpy()
    for s, row in zip(sentences, e):
        print(json.dumps({"text": s, "ids": [int(x) for x in row if x != 0]}, ensure_ascii=False))


def inputs(argv):
    """Each file's inputs and outputs, names and shapes."""
    for path in argv:
        g = onnx.load(path, load_external_data=False).graph
        shape = lambda v: [d.dim_param or d.dim_value for d in v.type.tensor_type.shape.dim]
        print(os.path.basename(path), [(i.name, shape(i)) for i in g.input], [(o.name, shape(o)) for o in g.output])


if __name__ == "__main__":
    {"text": text, "clip-text": clip_text, "image": image, "ids": ids, "inputs": inputs}[sys.argv[1]](sys.argv[2:])
