/* Copyright (c) Cloud Software Group, Inc. 
 * 
 * Redistribution and use in source and binary forms, 
 * with or without modification, are permitted provided 
 * that the following conditions are met: 
 * 
 * *   Redistributions of source code must retain the above 
 *     copyright notice, this list of conditions and the 
 *     following disclaimer. 
 * *   Redistributions in binary form must reproduce the above 
 *     copyright notice, this list of conditions and the 
 *     following disclaimer in the documentation and/or other 
 *     materials provided with the distribution. 
 * 
 * THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND 
 * CONTRIBUTORS "AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, 
 * INCLUDING, BUT NOT LIMITED TO, THE IMPLIED WARRANTIES OF 
 * MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE 
 * DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR 
 * CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL, 
 * SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, 
 * BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR 
 * SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS 
 * INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY, 
 * WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING 
 * NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE 
 * OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF 
 * SUCH DAMAGE.
 */

using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace XenCenterLib
{
    public static class StreamUtilities
    {
        private enum HashMethod
        {
            Sha1,
            Sha256
        }

        private static string StringOf(this HashMethod method)
        {
            switch (method)
            {
                case HashMethod.Sha1:
                    return "SHA1";
                case HashMethod.Sha256:
                    return "SHA256";
                default:
                    throw new ArgumentOutOfRangeException(nameof(method), method, null);
            }
        }

        private static HashAlgorithm CreateHashAlgorithm(string algorithmName)
        {
            switch (algorithmName?.ToUpperInvariant())
            {
                case "SHA1":
                    return SHA1.Create();
                case "SHA256":
                    return SHA256.Create();
                case "SHA384":
                    return SHA384.Create();
                case "SHA512":
                    return SHA512.Create();
                case "MD5":
                    return MD5.Create();
                default:
                    return null;
            }
        }

        /// <summary>
        /// Perform a copy of the contents of one stream class to another in a buffered fashion
        /// </summary>
        /// <param name="inputData">Source data</param>
        /// <param name="outputData">Target stream</param>
        public static void BufferedStreamCopy(Stream inputData, Stream outputData)
            => BufferedStreamCopy(inputData, outputData, null);

        internal static void BufferedStreamCopy(Stream inputData, Stream outputData, Action checkCancellation)
        {
            if (inputData == null)
                throw new ArgumentNullException(nameof(inputData));

            if (outputData == null)
                throw new ArgumentNullException(nameof(outputData));

            const int bufferSize = 64 * 1024;
            if (checkCancellation == null)
                inputData.CopyTo(outputData, bufferSize);
            else
            {
                var buffer = new byte[bufferSize];
                while (true)
                {
                    checkCancellation();
                    var n = inputData.Read(buffer, 0, buffer.Length);
                    if (n == 0)
                        break;
                    outputData.Write(buffer, 0, n);
                }
            }

            outputData.Flush();
        }

        public static byte[] ComputeHash(Stream stream, out string hashAlgorithm)
        {
            hashAlgorithm = HashMethod.Sha256.StringOf();

            using (var hasher = CreateHashAlgorithm(hashAlgorithm))
                return hasher?.ComputeHash(stream);
        }

        public static byte[] ComputeSignedHash(Stream stream, X509Certificate2 certificate, out string hashAlgorithm)
        {
            hashAlgorithm = HashMethod.Sha256.StringOf();

            if (!certificate.SignatureAlgorithm.FriendlyName.ToUpper().Contains(hashAlgorithm))
            {
                hashAlgorithm = HashMethod.Sha1.StringOf();
                if (!certificate.SignatureAlgorithm.FriendlyName.ToUpper().Contains(hashAlgorithm))
                    throw new NotSupportedException("Unsupported hash algorithm");
            }

            byte[] hash;
            using (var hasher = CreateHashAlgorithm(hashAlgorithm))
                hash = hasher?.ComputeHash(stream);

            using (var rsa = certificate.GetRSAPrivateKey())
            {
                if (hash == null || rsa == null)
                    return null;

                if (hashAlgorithm == HashMethod.Sha256.StringOf())
                    return rsa.SignData(hash, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

                return rsa.SignHash(hash, HashAlgorithmName.SHA1, RSASignaturePadding.Pkcs1);
            }
        }

        public static bool VerifyAgainstDigest(Stream stream, long limit, string algorithmName, byte[] digest, X509Certificate2 certificate = null)
        {
            if (limit < 0)
                throw new ArgumentOutOfRangeException(nameof(limit));
            byte[] buffer = new byte[64 * 1024];

            using (var hashAlgorithm = CreateHashAlgorithm(algorithmName))
            {
                // Validate the algorithm.
                if (hashAlgorithm == null)
                    throw new NotSupportedException($"{algorithmName} is not a valid hash algorithm");

                // Consume exactly this entry, even on streams that return short reads.
                while (limit > 0)
                {
                    var count = stream.Read(buffer, 0, (int)Math.Min(limit, buffer.Length));
                    if (count == 0)
                        return false;
                    hashAlgorithm.TransformBlock(buffer, 0, count, buffer, 0);
                    limit -= count;
                }
                hashAlgorithm.TransformFinalBlock(Array.Empty<byte>(), 0, 0);

                if (certificate == null)
                    return digest.SequenceEqual(hashAlgorithm.Hash);

                using (var rsa = certificate.GetRSAPublicKey())
                {
                    if (rsa == null)
                        return false;

                    if (algorithmName.ToUpperInvariant() == HashMethod.Sha256.StringOf())
                        return rsa.VerifyData(hashAlgorithm.Hash, digest, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

                    return rsa.VerifyHash(hashAlgorithm.Hash, digest, HashAlgorithmName.SHA1, RSASignaturePadding.Pkcs1);
                }
            }
        }
    }
}
