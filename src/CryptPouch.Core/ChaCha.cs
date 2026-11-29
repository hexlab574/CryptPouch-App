using System.Buffers.Binary;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Macs;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;

namespace CryptPouch.Core
{
    /// <summary>Raw ChaCha20 block function and HChaCha20 (RFC 8439 / draft-irtf-cfrg-xchacha).</summary>
    internal static class ChaCha20Core
    {
        private const uint C0 = 0x61707865, C1 = 0x3320646e, C2 = 0x79622d32, C3 = 0x6b206574;

        private static uint Rotl(uint v, int c) => (v << c) | (v >> (32 - c));

        private static void Qr(ref uint a, ref uint b, ref uint c, ref uint d)
        {
            a += b; d ^= a; d = Rotl(d, 16);
            c += d; b ^= c; b = Rotl(b, 12);
            a += b; d ^= a; d = Rotl(d, 8);
            c += d; b ^= c; b = Rotl(b, 7);
        }

        private static void Rounds(Span<uint> w)
        {
            for (var i = 0; i < 10; i++)
            {
                Qr(ref w[0], ref w[4], ref w[8], ref w[12]);
                Qr(ref w[1], ref w[5], ref w[9], ref w[13]);
                Qr(ref w[2], ref w[6], ref w[10], ref w[14]);
                Qr(ref w[3], ref w[7], ref w[11], ref w[15]);
                Qr(ref w[0], ref w[5], ref w[10], ref w[15]);
                Qr(ref w[1], ref w[6], ref w[11], ref w[12]);
                Qr(ref w[2], ref w[7], ref w[8], ref w[13]);
                Qr(ref w[3], ref w[4], ref w[9], ref w[14]);
            }
        }

        /// <summary>64-byte keystream block for a 32-byte key, 32-bit counter and 12-byte nonce.</summary>
        public static void Block(ReadOnlySpan<byte> key32, uint counter, ReadOnlySpan<byte> nonce12, Span<byte> out64)
        {
            Span<uint> s = stackalloc uint[16];
            Span<uint> w = stackalloc uint[16];

            s[0] = C0; s[1] = C1; s[2] = C2; s[3] = C3;
            for (var i = 0; i < 8; i++)
                s[4 + i] = BinaryPrimitives.ReadUInt32LittleEndian(key32.Slice(i * 4, 4));
            s[12] = counter;
            for (var i = 0; i < 3; i++)
                s[13 + i] = BinaryPrimitives.ReadUInt32LittleEndian(nonce12.Slice(i * 4, 4));
            s.CopyTo(w);

            Rounds(w);

            for (var i = 0; i < 16; i++)
                BinaryPrimitives.WriteUInt32LittleEndian(out64.Slice(i * 4, 4), w[i] + s[i]);
        }

        /// <summary>HChaCha20: derive a 32-byte subkey from key + 16-byte nonce prefix.</summary>
        public static void HChaCha20(ReadOnlySpan<byte> key32, ReadOnlySpan<byte> nonce16, Span<byte> out32)
        {
            Span<uint> s = stackalloc uint[16];
            Span<uint> w = stackalloc uint[16];

            s[0] = C0; s[1] = C1; s[2] = C2; s[3] = C3;
            for (var i = 0; i < 8; i++)
                s[4 + i] = BinaryPrimitives.ReadUInt32LittleEndian(key32.Slice(i * 4, 4));
            for (var i = 0; i < 4; i++)
                s[12 + i] = BinaryPrimitives.ReadUInt32LittleEndian(nonce16.Slice(i * 4, 4));
            s.CopyTo(w);

            Rounds(w);

            // No final addition; output is words 0..3 followed by words 12..15.
            for (var i = 0; i < 4; i++)
                BinaryPrimitives.WriteUInt32LittleEndian(out32.Slice(i * 4, 4), w[i]);
            for (var i = 0; i < 4; i++)
                BinaryPrimitives.WriteUInt32LittleEndian(out32.Slice(16 + i * 4, 4), w[12 + i]);
        }
    }

    /// <summary>Incremental ChaCha20 keystream (counter starts at 1 for payload data).</summary>
    internal sealed class ChaCha20Keystream
    {
        private readonly byte[] _key;
        private readonly byte[] _nonce12;
        private readonly byte[] _block = new byte[64];
        private uint _counter = 1;
        private int _pos = 64;

        public ChaCha20Keystream(byte[] key32, byte[] nonce12)
        {
            _key = key32;
            _nonce12 = nonce12;
        }

        public void Xor(ReadOnlySpan<byte> input, Span<byte> output)
        {
            for (var i = 0; i < input.Length; i++)
            {
                if (_pos == 64)
                {
                    ChaCha20Core.Block(_key, _counter++, _nonce12, _block);
                    _pos = 0;
                }
                output[i] = (byte)(input[i] ^ _block[_pos++]);
            }
        }
    }

    /// <summary>
    /// ChaCha20-Poly1305 AEAD (RFC 8439 §2.8). Accepts either a 12-byte nonce or a
    /// 24-byte nonce (XChaCha20: HChaCha20 subkey + zero-padded 12-byte nonce).
    /// Streaming: AAD once, then payload incrementally, then <see cref="Finish"/>.
    /// </summary>
    public sealed class ChaCha20Poly1305Aead
    {
        private readonly byte[] _key;
        private readonly byte[] _nonce12;
        private readonly Poly1305 _mac = new();
        private readonly ChaCha20Keystream _stream;
        private readonly bool _encrypt;
        private long _aadLen;
        private long _payloadLen;
        private bool _finished;

        public ChaCha20Poly1305Aead(byte[] key32, byte[] nonce, byte[] aad, bool encrypt)
        {
            if (key32.Length != 32)
                throw new CryptPouchException(Codes.BadInput, "ChaCha20 key must be 32 bytes");
            if (nonce.Length != 12 && nonce.Length != Sizes.XChaChaNonce)
                throw new CryptPouchException(Codes.BadInput, "ChaCha20 nonce must be 12 or 24 bytes");

            _encrypt = encrypt;

            if (nonce.Length == Sizes.XChaChaNonce)
            {
                var subkey = new byte[32];
                ChaCha20Core.HChaCha20(key32, nonce.AsSpan(0, 16), subkey);
                _key = subkey;
                _nonce12 = new byte[12];
                Buffer.BlockCopy(nonce, 16, _nonce12, 4, 8);
            }
            else
            {
                _key = (byte[])key32.Clone();
                _nonce12 = (byte[])nonce.Clone();
            }

            // Poly1305 one-time key = first 32 bytes of the counter-0 block.
            var block0 = new byte[64];
            ChaCha20Core.Block(_key, 0, _nonce12, block0);
            var polyKey = block0.AsSpan(0, 32).ToArray();
            Kdf.Zero(block0);

            _mac.Init(new KeyParameter(polyKey));
            Kdf.Zero(polyKey);

            _stream = new ChaCha20Keystream(_key, _nonce12);

            if (aad.Length > 0)
            {
                _mac.BlockUpdate(aad, 0, aad.Length);
                _aadLen = aad.Length;
                FeedPadding(aad.Length);
            }
        }

        private void FeedPadding(int length)
        {
            var rem = length % 16;
            if (rem == 0)
                return;
            var pad = new byte[16 - rem];
            _mac.BlockUpdate(pad, 0, pad.Length);
        }

        public void Transform(ReadOnlySpan<byte> input, Span<byte> output)
        {
            if (_finished)
                throw new CryptPouchException(Codes.BadInput, "AEAD already finished");

            _stream.Xor(input, output);

            // Poly1305 always covers the CIPHERTEXT: the bytes we produced when
            // encrypting, the bytes we were handed when decrypting.
            if (_encrypt)
            {
                var ct = output.ToArray();
                _mac.BlockUpdate(ct, 0, ct.Length);
            }
            else
            {
                var ct = input.ToArray();
                _mac.BlockUpdate(ct, 0, ct.Length);
            }
            _payloadLen += input.Length;
        }

        /// <summary>Finalize the MAC and return the 16-byte tag.</summary>
        public byte[] Finish()
        {
            if (_finished)
                throw new CryptPouchException(Codes.BadInput, "AEAD already finished");
            _finished = true;

            var rem = (int)(_payloadLen % 16);
            if (rem != 0)
            {
                var pad = new byte[16 - rem];
                _mac.BlockUpdate(pad, 0, pad.Length);
            }

            var lengths = new byte[16];
            BinaryPrimitives.WriteUInt64LittleEndian(lengths.AsSpan(0, 8), (ulong)_aadLen);
            BinaryPrimitives.WriteUInt64LittleEndian(lengths.AsSpan(8, 8), (ulong)_payloadLen);
            _mac.BlockUpdate(lengths, 0, lengths.Length);

            var tag = new byte[16];
            _mac.DoFinal(tag, 0);
            return tag;
        }

        /// <summary>Constant-time tag comparison.</summary>
        public static bool TagMatches(byte[] expected, byte[] actual)
        {
            if (expected.Length != 16 || actual.Length != 16)
                return false;
            var diff = 0;
            for (var i = 0; i < 16; i++)
                diff |= expected[i] ^ actual[i];
            return diff == 0;
        }
    }

    /// <summary>Streaming AES-256-GCM (BouncyCastle GcmBlockCipher, 128-bit tag).</summary>
    public sealed class AesGcmStream
    {
        private readonly GcmBlockCipher _gcm = new(new AesEngine());
        private readonly bool _encrypt;
        private readonly byte[] _out = new byte[65536 + 16];
        private readonly int _tagSize = 16;

        public AesGcmStream(byte[] key, byte[] nonce, byte[] aad, bool encrypt)
        {
            if (key.Length != 32)
                throw new CryptPouchException(Codes.BadInput, "AES key must be 32 bytes");
            if (nonce.Length != Sizes.Nonce)
                throw new CryptPouchException(Codes.BadInput, "GCM nonce must be 12 bytes");
            _encrypt = encrypt;
            _gcm.Init(encrypt, new AeadParameters(new KeyParameter(key), _tagSize * 8, nonce, aad));
        }

        /// <summary>
        /// Encrypt/decrypt one chunk. On encryption the tag is emitted by <see cref="Finish"/>.
        /// On decryption the final chunk is where the tag is verified.
        /// </summary>
        public byte[] Transform(byte[] chunk)
        {
            var size = _gcm.GetOutputSize(chunk.Length);
            var buffer = size <= _out.Length ? _out : new byte[size];
            var len = _gcm.ProcessBytes(chunk, 0, chunk.Length, buffer, 0);
            return buffer.AsSpan(0, len).ToArray();
        }

        /// <summary>Finish. Decryption returns the trailing plaintext or throws on a bad tag.</summary>
        public byte[] Finish()
        {
            var len = _gcm.DoFinal(_out, 0);
            return _out.AsSpan(0, len).ToArray();
        }

        /// <summary>
        /// Finish for encryption. BouncyCastle holds back the last partial block, so
        /// DoFinal returns that ciphertext tail followed by the 16-byte tag; the two
        /// must be split or the tag/ct boundary lands in the wrong place.
        /// </summary>
        public (byte[] CipherTail, byte[] Tag) FinishEncrypt()
        {
            var len = _gcm.DoFinal(_out, 0);
            if (len < _tagSize)
                throw new CryptPouchException(Codes.FormatNotSupported, "GCM finalisation returned no tag");
            var all = _out.AsSpan(0, len).ToArray();
            return (all.AsSpan(0, all.Length - _tagSize).ToArray(),
                all.AsSpan(all.Length - _tagSize).ToArray());
        }
    }
}
