# Builds Desktop/Translation/translation-catalog.json: pinned OPUS-MT (Helsinki-NLP, Apache-2.0) models for TRT's
# offline translation. Every file is pinned to a commit and a SHA-256; the model weights must be safetensors with the
# layout TRT's Marian engine reads. Run by a developer only (network); TRT never runs this.
import hashlib, json, struct, sys, urllib.request
PAIRS = sys.argv[1].split(",")
HF = "https://huggingface.co"
def get(url, headers=None):
    req = urllib.request.Request(url, headers=headers or {"User-Agent": "trt-catalog"})
    with urllib.request.urlopen(req, timeout=60) as r: return r.read()
def api(path): return json.loads(get(f"{HF}/api/models/{path}"))
out = []
for pair in PAIRS:
    src, tgt = pair.split("-"); repo = f"Helsinki-NLP/opus-mt-{src}-{tgt}"
    try: info = api(repo)
    except Exception as e: print("skip", pair, e); continue
    main = info["sha"]
    if info.get("license") not in ("apache-2.0", "cc-by-4.0") and "license:apache-2.0" not in info.get("tags", []): print("skip licence", pair, info.get("license")); continue
    weights_rev = None; weights = None
    for rev in [main] + [f"refs%2Fpr%2F{n}" for n in range(1, 6)]:
        try: tree = json.loads(get(f"{HF}/api/models/{repo}/tree/{rev}"))
        except Exception: continue
        st = [f for f in tree if f["path"] == "model.safetensors"]
        if st:
            weights = st[0]
            weights_rev = rev if rev == main else json.loads(get(f"{HF}/api/models/{repo}/commits/{rev}"))[0]["id"]
            break
    if not weights: print("skip no safetensors", pair); continue
    url = f"{HF}/{repo}/resolve/{weights_rev}/model.safetensors"
    head = get(url, {"User-Agent": "trt-catalog", "Range": "bytes=0-7"}); n = struct.unpack("<Q", head)[0]
    header = json.loads(get(url, {"User-Agent": "trt-catalog", "Range": f"bytes=8-{7+n}"}))
    config = json.loads(get(f"{HF}/{repo}/resolve/{main}/config.json"))
    ok = (config.get("model_type") == "marian" and not config.get("normalize_before") and config.get("share_encoder_decoder_embeddings", True)
          and "model.shared.weight" in header and "lm_head.weight" not in header and all(v["dtype"] == "F32" for k, v in header.items() if k != "__metadata__"))
    if not ok: print("skip layout", pair); continue
    files = [{"name": "model.safetensors", "url": url, "sha256": weights["lfs"]["oid"], "size": weights["lfs"]["size"]}]
    for name in ["config.json", "source.spm", "target.spm", "vocab.json"]:
        u = f"{HF}/{repo}/resolve/{main}/{name}"; data = get(u)
        files.append({"name": name, "url": u, "sha256": hashlib.sha256(data).hexdigest(), "size": len(data)})
    out.append({"id": f"opus-mt-{src}-{tgt}", "source": src, "target": tgt, "repository": repo, "revision": main, "licence": "Apache-2.0",
                "dModel": config["d_model"], "files": files, "size": sum(f["size"] for f in files)})
    print("ok", pair, sum(f["size"] for f in files))
json.dump({"version": 1, "models": out}, open(sys.argv[2], "w", newline="\n"), indent=1)
