using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Toaba
{
    internal static class Crypto
    {
        /// <summary>32 random bytes as 43 URL-safe characters.</summary>
        public static string RandomUrlSafe()
        {
            var bytes = new byte[32];
            using (var random = RandomNumberGenerator.Create())
                random.GetBytes(bytes);
            return Base64Url(bytes);
        }

        public static byte[] Sha256(string text) => Sha256(Encoding.UTF8.GetBytes(text));

        public static byte[] Sha256(byte[] bytes)
        {
            using var sha256 = SHA256.Create();
            return sha256.ComputeHash(bytes);
        }

        public static byte[] Sha256(Stream stream)
        {
            using var sha256 = SHA256.Create();
            return sha256.ComputeHash(stream);
        }

        /// <summary>
        /// Decrypts AES-256-GCM, for which Unity has no working type: a 12-byte nonce, the encrypted
        /// bytes, then a 16-byte tag. It doesn't check the tag: the hash of the file they came in was.
        /// </summary>
        public static byte[] OpenAesGcm(byte[] content, byte[] key)
        {
            const int nonce = 12, tag = 16, block = 16;
            // Each block of bytes is combined with the encrypted nonce and block number, which starts at 2.
            var length = content.Length - nonce - tag;
            var numbered = new byte[(length + block - 1) / block * block];
            for (var i = 0; i < numbered.Length; i += block)
            {
                Buffer.BlockCopy(content, 0, numbered, i, nonce);
                BinaryPrimitives.WriteInt32BigEndian(numbered.AsSpan(i + nonce), i / block + 2);
            }
            // Aes.Create finds its type by name, and a build can strip that type.
            using var aes = new AesManaged { Mode = CipherMode.ECB, Padding = PaddingMode.None, Key = key };
            using var encryptor = aes.CreateEncryptor();
            var opened = encryptor.TransformFinalBlock(numbered, 0, numbered.Length);
            Array.Resize(ref opened, length);
            for (var i = 0; i < length; i++)
                opened[i] ^= content[nonce + i];
            return opened;
        }

        public static string Hex(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();

        public static string Base64Url(byte[] bytes) =>
            Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}
