using System;
using System.IO;
using System.Security.Cryptography;
#if UNITY_EDITOR_WIN
using System.Buffers;
using System.Runtime.InteropServices;
#endif

namespace AvatarWorkbench.Authoring
{
    internal static class AuthorFileHash
    {
        internal static byte[] Compute(FileStream stream)
        {
#if UNITY_EDITOR_WIN
            // Unity's Mono SHA-256 runs in managed code. CNG hashes the same bytes with the OS provider.
            if (stream.Length >= 64 * 1024 && TryWindowsHash(stream, out var digest))
                return digest;
            stream.Position = 0;
#endif
            using (var sha = SHA256.Create())
                return sha.ComputeHash(stream);
        }

#if UNITY_EDITOR_WIN
        const string BCrypt = "bcrypt.dll";
        const int BufferSize = 64 * 1024;
        const int DigestSize = 32;

        static bool TryWindowsHash(FileStream stream, out byte[] digest)
        {
            digest = null;
            try
            {
                if (BCryptOpenAlgorithmProvider(out var algorithm, "SHA256", null, 0) != 0)
                    return false;
                try
                {
                    if (BCryptCreateHash(algorithm, out var hash, IntPtr.Zero, 0, IntPtr.Zero, 0, 0) != 0)
                        return false;
                    try
                    {
                        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
                        try
                        {
                            int count;
                            while ((count = stream.Read(buffer, 0, BufferSize)) > 0)
                                if (BCryptHashData(hash, buffer, count, 0) != 0)
                                    return false;

                            var bytes = new byte[DigestSize];
                            if (BCryptFinishHash(hash, bytes, bytes.Length, 0) != 0)
                                return false;
                            digest = bytes;
                            return true;
                        }
                        finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
                    }
                    finally { BCryptDestroyHash(hash); }
                }
                finally { BCryptCloseAlgorithmProvider(algorithm, 0); }
            }
            catch (DllNotFoundException) { return false; }
            catch (EntryPointNotFoundException) { return false; }
        }

        [DllImport(BCrypt, CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern int BCryptOpenAlgorithmProvider(out IntPtr algorithm, string id, string implementation, int flags);

        [DllImport(BCrypt, ExactSpelling = true)]
        static extern int BCryptCreateHash(IntPtr algorithm, out IntPtr hash, IntPtr objectBuffer, int objectSize,
            IntPtr secret, int secretSize, int flags);

        [DllImport(BCrypt, ExactSpelling = true)]
        static extern int BCryptHashData(IntPtr hash, [In] byte[] input, int length, int flags);

        [DllImport(BCrypt, ExactSpelling = true)]
        static extern int BCryptFinishHash(IntPtr hash, [Out] byte[] output, int length, int flags);

        [DllImport(BCrypt, ExactSpelling = true)]
        static extern int BCryptDestroyHash(IntPtr hash);

        [DllImport(BCrypt, ExactSpelling = true)]
        static extern int BCryptCloseAlgorithmProvider(IntPtr algorithm, int flags);
#endif
    }
}
