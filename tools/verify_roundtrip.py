#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""Reverse compatibility check: read C#-written volumes with the real Python
implementation. Prints one line per volume and a final PASS/FAIL tally."""
import base64
import hashlib
import json
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
SRC = os.environ.get("CRYPTPOUCH_SRC") or os.path.dirname(HERE)
sys.path.insert(0, SRC)

os.environ.setdefault("CRYPTPOUCH_LANG", "zh")
os.environ.setdefault("CRYPTPOUCH_ITERATIONS", "600000")
os.environ.setdefault("CRYPTPOUCH_ARGON2_TIME", "3")
os.environ.setdefault("CRYPTPOUCH_ARGON2_MEM", "65536")
os.environ.setdefault("CRYPTPOUCH_ARGON2_PARALLEL", "4")

import cp_shared  # noqa: E402
import cp_crypto  # noqa: E402
import cp_files  # noqa: E402

OUT = os.path.join(HERE, "roundtrip")
passes = 0
fails = 0


def report(ok, name, detail=""):
    global passes, fails
    if ok:
        passes += 1
        print("PASS  {:<22} {}".format(name, detail))
    else:
        fails += 1
        print("FAIL  {:<22} {}".format(name, detail))


def decrypt_text(alg, password, cipher_b64):
    if alg == "gcm":
        return cp_crypto.AESGCMTool(password).decrypt(cipher_b64)
    if alg == "cbc":
        return cp_crypto.AESCBCWithHMACTool(password).decrypt(cipher_b64)
    if alg == "chacha20":
        return cp_crypto.ChaCha20Poly1305Tool(password).decrypt(cipher_b64)
    if alg == "xchacha20":
        return cp_crypto.XChaCha20Poly1305Tool(password).decrypt(cipher_b64)
    raise ValueError("unknown alg: " + alg)


texts = json.load(open(os.path.join(OUT, "text.json"), encoding="utf-8"))["text"]
for case in texts:
    name = case["name"]
    try:
        plain = decrypt_text(case["alg"], case["password"], case["cipher_b64"])
        report(plain == case["plaintext"], name, "format={}".format(
            cp_shared.PREFIX_AES_V4.decode("latin-1") if name == "rt_gcm" else "ok"))
        if plain != case["plaintext"]:
            report(False, name, "plaintext mismatch: {!r} != {!r}".format(plain, case["plaintext"]))
    except Exception as exc:  # noqa: BLE001
        report(False, name, "{}: {}".format(type(exc).__name__, exc))

files = json.load(open(os.path.join(OUT, "files.json"), encoding="utf-8"))["files"]
for case in files:
    name = case["name"]
    enc = os.path.join(OUT, "files", case["enc_file"])
    out = os.path.join(OUT, "dec", name + ".bin")
    os.makedirs(os.path.dirname(out), exist_ok=True)
    try:
        cp_files.decrypt_file(enc, out, case["password"])
        digest = hashlib.sha256(open(out, "rb").read()).hexdigest()
        size = os.path.getsize(out)
        ok = digest == case["plain_sha256"] and size == case["plain_size"]
        report(ok, name, "size={} sha256={}".format(size, digest[:16]))
    except Exception as exc:  # noqa: BLE001
        report(False, name, "{}: {}".format(type(exc).__name__, exc))

print("\nRESULT: pass={} fail={}".format(passes, fails))
sys.exit(0 if fails == 0 else 1)
