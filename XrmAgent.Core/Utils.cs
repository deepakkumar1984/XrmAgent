using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace PowerAgentBox
{
    public class Utils
    {
        private const int KeySizeBits = 256;
        private const int BlockSizeBits = 128; // AES block size is always 128 bits (16 bytes)


        public static string GetCurrentDate()
        {
            return DateTime.Now.ToLongDateString();
        }

        [Obsolete("AES-CBC is unauthenticated and is retained only for legacy compatibility; do not create new encrypted configuration with it.")]
        public static string Encrypt(string plainText, string key)
        {
            if (string.IsNullOrEmpty(plainText)) throw new ArgumentNullException(nameof(plainText));
            var keyBytes = DecodeKey(key);

            using Aes aes = Aes.Create();
            aes.KeySize = KeySizeBits;
            aes.BlockSize = BlockSizeBits;
            try { aes.Key = keyBytes; }
            finally { CryptographicOperations.ZeroMemory(keyBytes); }

            // Generates a cryptographically secure random IV automatically
            aes.GenerateIV();
            byte[] iv = aes.IV;

            using MemoryStream ms = new MemoryStream();
            // Write the IV directly to the beginning of the stream unencrypted
            ms.Write(iv, 0, iv.Length);

            using (ICryptoTransform encryptor = aes.CreateEncryptor())
            using (CryptoStream cs = new CryptoStream(ms, encryptor, CryptoStreamMode.Write))
            using (StreamWriter sw = new StreamWriter(cs, Encoding.UTF8))
            {
                sw.Write(plainText);
            }

            return Convert.ToBase64String(ms.ToArray());
        }

        [Obsolete("AES-CBC is unauthenticated and is retained only to read legacy configuration during migration.")]
        public static string Decrypt(string cipherText, string key)
        {
            if (string.IsNullOrEmpty(cipherText)) throw new ArgumentNullException(nameof(cipherText));
            byte[] cipherBytes = Convert.FromBase64String(cipherText);
            if (cipherBytes.Length < 32 || (cipherBytes.Length - 16) % 16 != 0)
                throw new ArgumentException("The legacy ciphertext is malformed.", nameof(cipherText));
            var keyBytes = DecodeKey(key);
            using Aes aes = Aes.Create();
            aes.KeySize = KeySizeBits;
            aes.BlockSize = BlockSizeBits;
            try { aes.Key = keyBytes; }
            finally { CryptographicOperations.ZeroMemory(keyBytes); }
            // Extract the IV from the beginning of the cipherBytes
            byte[] iv = new byte[BlockSizeBits / 8];
            Array.Copy(cipherBytes, 0, iv, 0, iv.Length);
            aes.IV = iv;
            using MemoryStream ms = new MemoryStream(cipherBytes, iv.Length, cipherBytes.Length - iv.Length);
            using ICryptoTransform decryptor = aes.CreateDecryptor();
            using CryptoStream cs = new CryptoStream(ms, decryptor, CryptoStreamMode.Read);
            using StreamReader sr = new StreamReader(cs, Encoding.UTF8);
            return sr.ReadToEnd();
        }

        private static byte[] DecodeKey(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) throw new ArgumentException("A Base64-encoded 256-bit key is required.", nameof(key));
            byte[] bytes;
            try { bytes = Convert.FromBase64String(key); }
            catch (FormatException) { throw new ArgumentException("The key must be valid Base64.", nameof(key)); }
            if (bytes.Length == KeySizeBits / 8) return bytes;
            CryptographicOperations.ZeroMemory(bytes);
            throw new ArgumentException("The decoded key must contain 32 bytes.", nameof(key));
        }
    }
}
