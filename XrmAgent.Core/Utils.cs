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

        public static string Encrypt(string plainText, string key)
        {
            if (string.IsNullOrEmpty(plainText)) throw new ArgumentNullException(nameof(plainText));
            if (key == null || key.Length != KeySizeBits / 8) throw new ArgumentException($"Key must be {KeySizeBits / 8} bytes.", nameof(key));

            using Aes aes = Aes.Create();
            aes.KeySize = KeySizeBits;
            aes.BlockSize = BlockSizeBits;
            aes.Key = Convert.FromBase64String(key);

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

        public static string Decrypt(string cipherText, string key)
        {
            if (string.IsNullOrEmpty(cipherText)) throw new ArgumentNullException(nameof(cipherText));
            if (key == null || key.Length != KeySizeBits / 8) throw new ArgumentException($"Key must be {KeySizeBits / 8} bytes.", nameof(key));
            byte[] cipherBytes = Convert.FromBase64String(cipherText);
            using Aes aes = Aes.Create();
            aes.KeySize = KeySizeBits;
            aes.BlockSize = BlockSizeBits;
            aes.Key = Convert.FromBase64String(key);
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
    }
}
