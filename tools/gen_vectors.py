#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""Generate deterministic cross-language test vectors from the real
CryptPouch v2.13.0 implementation.

The random source is replaced by a seeded SHA-256 stream so every salt/nonce is
reproducible; the salt and nonce actually packed into the output are read back
out of the ciphertext instead of assumed.
"""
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
from Crypto.Random import get_random_bytes as _orig  # noqa: E402

OUT = os.path.join(HERE, "vectors")
FILES = os.path.join(OUT, "files")
os.makedirs(FILES, exist_ok=True)


class DetRng:
    def __init__(self, label):
        self.label = label
        self.ctr = 0

    def __call__(self, n):
        out = b""
        while len(out) < n:
            h = hashlib.sha256(b"cryptpouch-vector:" + self.label.encode() + b":" + str(self.ctr).encode()).digest()
            out += h
            self.ctr += 1
        return out[:n]


def use(label):
    import Crypto.Random as R
    R.get_random_bytes = DetRng(label)


def restore():
    import Crypto.Random as R
    R.get_random_bytes = _orig


def b64(b):
    return base64.b64encode(b).decode()


TEXT_CASES = [
    ("ascii", "The quick brown fox jumps over the lazy dog 0123456789."),
    ("cjk", "加密工具箱：你好，世界！包含中文标点、全角字符（测试）。"),
    ("emoji", "emoji test 🔐🗝️✅ and newline\nsecond line\ttab"),
    ("tiny", "x"),
    ("long", ("Lorem ipsum dolor sit amet, consectetur adipiscing elit. " * 40).strip()),
]

PW_PRIMARY = "CorrectHorseBatteryStaple9"

vectors = {"text": [], "files": [], "meta": {}}

for name, plain in TEXT_CASES:
    use("cp4-" + name)
    ct = cp_crypto.AESGCMTool(PW_PRIMARY).encrypt(plain)
    restore()
    pack = base64.b64decode(ct)
    vectors["text"].append({
        "name": "cp4_" + name, "format": "$CP4$", "alg": "aes-gcm-argon2id",
        "password": PW_PRIMARY, "plaintext": plain, "cipher_b64": ct,
        "salt_hex": pack[5:21].hex(), "nonce_hex": pack[21:33].hex(),
        "kdf": {"time": cp_shared.ARGON2_TIME_COST, "memory_kib": cp_shared.ARGON2_MEMORY_COST_KIB,
                "parallelism": cp_shared.ARGON2_PARALLELISM},
    })

from Crypto.Cipher import AES  # noqa: E402

for name, plain in [("v3", "legacy v3 payload"), ("cjk_v3", "旧格式中文测试")]:
    use("cp3-" + name)
    salt = _orig(16)
    nonce = _orig(12)
    restore()
    key = cp_crypto.derive_argon2_key(PW_PRIMARY, salt)
    c = AES.new(key, AES.MODE_GCM, nonce=nonce)
    ct, tag = c.encrypt_and_digest(plain.encode("utf-8"))
    vectors["text"].append({
        "name": "cp3_" + name, "format": "$CP3$", "alg": "aes-gcm-argon2id-noaad",
        "password": PW_PRIMARY, "plaintext": plain,
        "cipher_b64": b64(cp_shared.PREFIX_AES_V3 + salt + nonce + tag + ct),
        "salt_hex": salt.hex(), "nonce_hex": nonce.hex(),
        "kdf": {"time": cp_shared.ARGON2_TIME_COST, "memory_kib": cp_shared.ARGON2_MEMORY_COST_KIB,
                "parallelism": cp_shared.ARGON2_PARALLELISM},
    })

for name, prefix in [("v2", cp_shared.PREFIX_AES_GCM_V2), ("bare", b"")]:
    use("gcm2-" + name)
    salt = _orig(16)
    nonce = _orig(12)
    restore()
    key = cp_crypto.derive_key(PW_PRIMARY, salt, cp_shared.DEFAULT_ITERATIONS)
    c = AES.new(key, AES.MODE_GCM, nonce=nonce)
    ct, tag = c.encrypt_and_digest(("pbkdf2 payload " + name).encode("utf-8"))
    vectors["text"].append({
        "name": "gcm2_" + name, "format": "$AG2$" if prefix else "(none)",
        "alg": "aes-gcm-pbkdf2-sha256",
        "password": PW_PRIMARY, "plaintext": "pbkdf2 payload " + name,
        "cipher_b64": b64(prefix + salt + nonce + tag + ct),
        "salt_hex": salt.hex(), "nonce_hex": nonce.hex(),
        "kdf": {"iterations": cp_shared.DEFAULT_ITERATIONS, "hash": "sha256", "dk_len": 32},
    })

for name, plain in [("ac3", "CBC HMAC separated keys"), ("ac3_cjk", "AES-CBC 中文内容测试")]:
    use("ac3-" + name)
    ct = cp_crypto.AESCBCWithHMACTool(PW_PRIMARY).encrypt(plain)
    restore()
    pack = base64.b64decode(ct)
    vectors["text"].append({
        "name": "ac3_" + name, "format": "$AC3$", "alg": "aes-cbc-hmac-sha256-hkdf",
        "password": PW_PRIMARY, "plaintext": plain, "cipher_b64": ct,
        "salt_hex": pack[5:21].hex(), "iv_hex": pack[21:37].hex(),
        "kdf": {"iterations": cp_shared.DEFAULT_ITERATIONS, "hash": "sha256", "dk_len": 32},
    })

from Crypto.Hash import SHA256, HMAC  # noqa: E402

for name, plain in [("ac2", "CBC HMAC same key (legacy)")]:
    use("ac2-" + name)
    salt = _orig(16)
    iv = _orig(16)
    restore()
    key = cp_crypto.derive_key(PW_PRIMARY, salt, cp_shared.DEFAULT_ITERATIONS)
    c = AES.new(key, AES.MODE_CBC, iv=iv)
    ct = c.encrypt(cp_crypto.pkcs7_pad(plain.encode("utf-8")))
    h = HMAC.new(key, digestmod=SHA256)
    h.update(iv + ct)
    vectors["text"].append({
        "name": "ac2_" + name, "format": "$AC2$", "alg": "aes-cbc-hmac-sha256-samekey",
        "password": PW_PRIMARY, "plaintext": plain,
        "cipher_b64": b64(cp_shared.PREFIX_AES_CBC_V2 + salt + iv + h.digest() + ct),
        "salt_hex": salt.hex(), "iv_hex": iv.hex(),
        "kdf": {"iterations": cp_shared.DEFAULT_ITERATIONS, "hash": "sha256", "dk_len": 32},
    })

from Crypto.Cipher import ChaCha20_Poly1305  # noqa: E402

for fmt, prefix, name in [("$CC2$", cp_shared.PREFIX_CHACHA20_V2, "cc2"),
                          ("$CC1$", cp_shared.PREFIX_CHACHA20, "cc1")]:
    use(name + "-x")
    salt = _orig(16)
    nonce = _orig(12)
    restore()
    key = cp_crypto.derive_argon2_key(PW_PRIMARY, salt)
    c = ChaCha20_Poly1305.new(key=key, nonce=nonce)
    if fmt == "$CC2$":
        c.update(prefix + salt + nonce)
    ct, tag = c.encrypt_and_digest(("chacha payload " + name).encode("utf-8"))
    vectors["text"].append({
        "name": "chacha_" + name, "format": fmt,
        "alg": "chacha20-poly1305-argon2id" + ("-aad" if fmt == "$CC2$" else "-noaad"),
        "password": PW_PRIMARY, "plaintext": "chacha payload " + name,
        "cipher_b64": b64(prefix + salt + nonce + tag + ct),
        "salt_hex": salt.hex(), "nonce_hex": nonce.hex(),
        "kdf": {"time": cp_shared.ARGON2_TIME_COST, "memory_kib": cp_shared.ARGON2_MEMORY_COST_KIB,
                "parallelism": cp_shared.ARGON2_PARALLELISM},
    })

for secure, name in [(False, "xs1_std"), (True, "xs1_high")]:
    use(name)
    ct = cp_crypto.XChaCha20Poly1305Tool(PW_PRIMARY, secure=secure).encrypt("xchacha payload " + name)
    restore()
    pack = base64.b64decode(ct)
    vectors["text"].append({
        "name": name, "format": "$XS1$", "alg": "xchacha20-poly1305-argon2id",
        "password": PW_PRIMARY, "plaintext": "xchacha payload " + name, "cipher_b64": ct,
        "kdf_header_hex": pack[5:11].hex(), "salt_hex": pack[11:27].hex(),
        "nonce_hex": pack[27:51].hex(),
        "kdf": {"time": 4 if secure else 3, "memory_kib": (256 * 1024) if secure else 65536,
                "parallelism": 4},
    })

import cp_files  # noqa: E402


def make_plain(name, size):
    p = os.path.join(FILES, name + ".txt")
    body = ("block-of-text-" + name + "-0123456789\n").encode("utf-8")
    data = (body * ((size // len(body)) + 1))[:size]
    with open(p, "wb") as f:
        f.write(data)
    return p, data


file_cases = [
    ("cp4_file_small", "aes-gcm", False, 20 * 1024),
    ("cp4_file_multiblock", "aes-gcm", False, 2 * 1024 * 1024 + 4096),
    ("xs1_file_small", "xchacha20", False, 20 * 1024),
    ("xs1_file_multiblock", "xchacha20", False, 2 * 1024 * 1024 + 4096),
    ("xs1_file_high", "xchacha20", True, 64 * 1024),
]

for name, cipher, secure, size in file_cases:
    plain_path, data = make_plain(name, size)
    enc_path = os.path.join(FILES, name + ".enc")
    use(name)
    cp_files.encrypt_file(plain_path, enc_path, PW_PRIMARY, cipher=cipher, secure=secure)
    restore()
    with open(enc_path, "rb") as f:
        head = f.read(80)
    vectors["files"].append({
        "name": name, "format": "$XS1$" if cipher == "xchacha20" else "$CP4$",
        "password": PW_PRIMARY, "plain_sha256": hashlib.sha256(data).hexdigest(),
        "plain_size": len(data), "enc_file": os.path.basename(enc_path),
        "plain_file": os.path.basename(plain_path), "head_hex": head.hex(),
    })

vectors["meta"] = {
    "source": "CryptPouch v2.13.0 python implementation",
    "argon2_default": {"time": 3, "memory_kib": 65536, "parallelism": 4},
    "argon2_high": {"time": 4, "memory_kib": 256 * 1024, "parallelism": 4},
    "pbkdf2_iterations": 600000,
    "constants": {"salt": 16, "nonce": 12, "tag": 16, "iv": 16, "hmac": 32,
                  "argon2_salt": 16, "xchacha_nonce": 24, "kdf_header": 6,
                  "chunk": 1024 * 1024},
}

with open(os.path.join(OUT, "vectors.json"), "w", encoding="utf-8") as f:
    json.dump(vectors, f, ensure_ascii=False, indent=1)

print("text vectors:", len(vectors["text"]), "file vectors:", len(vectors["files"]))
for v in vectors["text"]:
    print("  %-14s %-8s b64len=%d" % (v["name"], v["format"], len(v["cipher_b64"])))
for v in vectors["files"]:
    print("  %-20s %-7s %d bytes -> %s" % (v["name"], v["format"], v["plain_size"], v["enc_file"]))
