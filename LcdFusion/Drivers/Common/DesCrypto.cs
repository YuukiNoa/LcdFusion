using System;
using System.Collections.Generic;
using System.Security.Cryptography;

namespace LcdFusion.Drivers.Common
{
    /// <summary>
    /// DES-CBC and DES-ECB encryption helpers with thread-local cached DES transforms
    /// to eliminate per-packet symmetric algorithm handle churn (75-300x/sec).
    /// </summary>
    internal static class DesCrypto
    {
        private sealed class CachedDes : IDisposable
        {
            public readonly DES Provider;
            public readonly ICryptoTransform Transform;

            public CachedDes(CipherMode mode, byte[] key, byte[] iv)
            {
                Provider = DES.Create();
                Provider.Mode = mode;
                Provider.Padding = PaddingMode.None;
                Provider.Key = key;
                if (mode == CipherMode.CBC && iv != null)
                    Provider.IV = iv;
                Transform = Provider.CreateEncryptor();
            }

            public void Dispose()
            {
                try { Transform.Dispose(); } catch { }
                try { Provider.Dispose(); } catch { }
            }
        }

        [ThreadStatic]
        private static Dictionary<string, CachedDes> _cache;

        private static CachedDes GetOrCreate(CipherMode mode, byte[] key, byte[] iv)
        {
            var map = _cache ?? (_cache = new Dictionary<string, CachedDes>(4, StringComparer.Ordinal));
            ulong k = BitConverter.ToUInt64(key, 0);
            ulong v = iv != null ? BitConverter.ToUInt64(iv, 0) : 0UL;
            string cacheKey = ((int)mode).ToString() + ":" + k.ToString("X16") + ":" + v.ToString("X16");
            CachedDes entry;
            if (!map.TryGetValue(cacheKey, out entry))
            {
                if (map.Count >= 16)
                {
                    foreach (CachedDes old in map.Values) old.Dispose();
                    map.Clear();
                }
                entry = new CachedDes(mode, key, iv);
                map[cacheKey] = entry;
            }
            return entry;
        }

        public static byte[] EncryptCbcNoPadding(byte[] plaintext, byte[] key, byte[] iv)
        {
            if (plaintext == null) throw new ArgumentNullException("plaintext");
            if (plaintext.Length % 8 != 0) throw new ArgumentException("Plaintext length must be a multiple of 8 bytes.");
            if (key == null || key.Length != 8) throw new ArgumentException("DES key must be 8 bytes.");
            if (iv == null || iv.Length != 8) throw new ArgumentException("DES IV must be 8 bytes.");

            // TransformFinalBlock resets the CBC chaining state back to IV on completion when CanReuseTransform is true.
            CachedDes entry = GetOrCreate(CipherMode.CBC, key, iv);
            if (entry.Transform.CanReuseTransform)
                return entry.Transform.TransformFinalBlock(plaintext, 0, plaintext.Length);

            using (ICryptoTransform enc = entry.Provider.CreateEncryptor())
                return enc.TransformFinalBlock(plaintext, 0, plaintext.Length);
        }

        public static void EncryptCbcNoPaddingInto(byte[] plaintext, int srcOffset, int length, byte[] key, byte[] iv, byte[] dst, int dstOffset)
        {
            if (plaintext == null) throw new ArgumentNullException("plaintext");
            if (dst == null) throw new ArgumentNullException("dst");
            if (length % 8 != 0) throw new ArgumentException("Plaintext length must be a multiple of 8 bytes.");
            if (key == null || key.Length != 8) throw new ArgumentException("DES key must be 8 bytes.");
            if (iv == null || iv.Length != 8) throw new ArgumentException("DES IV must be 8 bytes.");
            if (length == 0) return;

            CachedDes entry = GetOrCreate(CipherMode.CBC, key, iv);
            ICryptoTransform enc = entry.Transform;
            if (enc.CanReuseTransform)
            {
                int written = enc.TransformBlock(plaintext, srcOffset, length, dst, dstOffset);
                // Reset CBC state back to IV cleanly for the next message.
                enc.TransformFinalBlock(plaintext, 0, 0);
                if (written != length)
                    throw new CryptographicException("Unexpected DES block output length.");
                return;
            }
            using (ICryptoTransform fresh = entry.Provider.CreateEncryptor())
            {
                byte[] res = fresh.TransformFinalBlock(plaintext, srcOffset, length);
                Buffer.BlockCopy(res, 0, dst, dstOffset, res.Length);
            }
        }

        public static byte[] EncryptEcbNoPadding(byte[] plaintext, byte[] key)
        {
            if (plaintext == null) throw new ArgumentNullException("plaintext");
            if (plaintext.Length % 8 != 0) throw new ArgumentException("Plaintext length must be a multiple of 8 bytes.");
            if (key == null || key.Length != 8) throw new ArgumentException("DES key must be 8 bytes.");

            CachedDes entry = GetOrCreate(CipherMode.ECB, key, null);
            if (entry.Transform.CanReuseTransform)
                return entry.Transform.TransformFinalBlock(plaintext, 0, plaintext.Length);

            using (ICryptoTransform enc = entry.Provider.CreateEncryptor())
                return enc.TransformFinalBlock(plaintext, 0, plaintext.Length);
        }
    }
}
