using System;
using System.Security.Cryptography;

namespace LcdFusion.Drivers.Common
{
    /// <summary>
    /// DES-CBC and DES-ECB encryption helpers using .NET Framework 4.8 in-box cryptography.
    /// </summary>
    internal static class DesCrypto
    {
        public static byte[] EncryptCbcNoPadding(byte[] plaintext, byte[] key, byte[] iv)
        {
            if (plaintext == null) throw new ArgumentNullException("plaintext");
            if (plaintext.Length % 8 != 0) throw new ArgumentException("Plaintext length must be a multiple of 8 bytes.");
            if (key == null || key.Length != 8) throw new ArgumentException("DES key must be 8 bytes.");
            if (iv == null || iv.Length != 8) throw new ArgumentException("DES IV must be 8 bytes.");

            using (var des = new DESCryptoServiceProvider())
            {
                des.Mode = CipherMode.CBC;
                des.Padding = PaddingMode.None;
                des.Key = key;
                des.IV = iv;
                using (ICryptoTransform enc = des.CreateEncryptor())
                {
                    return enc.TransformFinalBlock(plaintext, 0, plaintext.Length);
                }
            }
        }

        public static byte[] EncryptEcbNoPadding(byte[] plaintext, byte[] key)
        {
            if (plaintext == null) throw new ArgumentNullException("plaintext");
            if (plaintext.Length % 8 != 0) throw new ArgumentException("Plaintext length must be a multiple of 8 bytes.");
            if (key == null || key.Length != 8) throw new ArgumentException("DES key must be 8 bytes.");

            using (var des = new DESCryptoServiceProvider())
            {
                des.Mode = CipherMode.ECB;
                des.Padding = PaddingMode.None;
                des.Key = key;
                using (ICryptoTransform enc = des.CreateEncryptor())
                {
                    return enc.TransformFinalBlock(plaintext, 0, plaintext.Length);
                }
            }
        }
    }
}
