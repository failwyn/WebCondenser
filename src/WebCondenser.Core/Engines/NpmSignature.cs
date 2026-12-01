using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace WebCondenser.Engines;

// Verifies npm registry signatures.
internal static class NpmSignature
{
    // Public keys of registry.npmjs.org, from https://registry.npmjs.org/-/npm/v1/keys.
    private static readonly Dictionary<string, string> TrustedKeys = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["SHA256:DhQ8wR5APBvFHLF/+Tc+AYvPOdTpcIDqOhxsBHRwC7U"] =
            "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEY6Ya7W++7aUPzvMTrezH6Ycx3c+HOKYCcNGybJZSCJq/fd7Qa8uuAKtdIkUQtQiEKERhAmE5lMMJhP8OkDOa2g==",
        ["SHA256:jl3bwswu80PjjokCgh0o2w5c2U4LhQAE57gj9cz1kzA"] =
            "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE1Olb3zMAFFxXKHiIkQO5cJ3Yhl5i6UPp+IhuteBJbuHcA5UogKo0EWtlWwW6KSaKoTNEYL7JlCQiVnkhBktUgg==",
    };

    // Keys the registry has retired; each still stands for the versions published before that day.
    private static readonly Dictionary<string, DateTime> Retired = new Dictionary<string, DateTime>(StringComparer.Ordinal)
    {
        ["SHA256:jl3bwswu80PjjokCgh0o2w5c2U4LhQAE57gj9cz1kzA"] = new DateTime(2025, 1, 29, 0, 0, 0, DateTimeKind.Utc),
    };

    // True when only a retired key signed, so that the day the version was published decides.
    public static bool NeedsPublishTime(IEnumerable<KeyValuePair<string, string>> signatures)
    {
        List<string> keys = signatures.Select(s => s.Key).Where(TrustedKeys.ContainsKey).ToList();
        return keys.Count > 0 && keys.All(Retired.ContainsKey);
    }

    // DER header of a P-256 SubjectPublicKeyInfo; the 64-byte point follows.
    private static readonly byte[] SpkiPrefix =
    {
        0x30, 0x59, 0x30, 0x13, 0x06, 0x07, 0x2A, 0x86, 0x48, 0xCE, 0x3D, 0x02, 0x01,
        0x06, 0x08, 0x2A, 0x86, 0x48, 0xCE, 0x3D, 0x03, 0x01, 0x07, 0x03, 0x42, 0x00, 0x04,
    };

    // signatures: pairs of key id and base64 DER signature, as found in "dist.signatures". published: when the registry says the version came out.
    public static bool Verify(string package, string version, string integrity, IEnumerable<KeyValuePair<string, string>> signatures, DateTime? published = null)
    {
        byte[] message = Encoding.UTF8.GetBytes(package + "@" + version + ":" + integrity);
        foreach (KeyValuePair<string, string> signature in signatures)
        {
            if (!TrustedKeys.TryGetValue(signature.Key, out string? key))
            {
                continue;
            }

            if (Retired.TryGetValue(signature.Key, out DateTime retired) && (published == null || published.Value.ToUniversalTime() >= retired))
            {
                continue;
            }

            try
            {
                if (VerifyOne(Convert.FromBase64String(key), message, Convert.FromBase64String(signature.Value)))
                {
                    return true;
                }
            }
            catch (FormatException)
            {
            }
            catch (CryptographicException)
            {
            }
        }

        return false;
    }

    private static bool VerifyOne(byte[] spki, byte[] message, byte[] derSignature)
    {
        if (spki.Length != SpkiPrefix.Length + 64 || !spki.Take(SpkiPrefix.Length).SequenceEqual(SpkiPrefix))
        {
            return false;
        }

        byte[]? signature = DerToFixed(derSignature);
        if (signature == null)
        {
            return false;
        }

        var parameters = new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint
            {
                X = spki.Skip(SpkiPrefix.Length).Take(32).ToArray(),
                Y = spki.Skip(SpkiPrefix.Length + 32).Take(32).ToArray(),
            },
        };

        using ECDsa ecdsa = ECDsa.Create();
        ecdsa.ImportParameters(parameters);
        return ecdsa.VerifyData(message, signature, HashAlgorithmName.SHA256);
    }

    // DER SEQUENCE { INTEGER r, INTEGER s } -> r || s, 32 bytes each.
    private static byte[]? DerToFixed(byte[] der)
    {
        int position = 0;
        if (der.Length < 8 || der[position++] != 0x30)
        {
            return null;
        }

        int sequenceLength = der[position++];
        if ((sequenceLength & 0x80) != 0 || sequenceLength != der.Length - 2)
        {
            return null;
        }

        var result = new byte[64];
        for (int part = 0; part < 2; part++)
        {
            if (position + 2 > der.Length || der[position++] != 0x02)
            {
                return null;
            }

            int length = der[position++];
            if (length <= 0 || length > 33 || position + length > der.Length)
            {
                return null;
            }

            int skip = length == 33 ? 1 : 0;
            if (skip == 1 && der[position] != 0)
            {
                return null;
            }

            int count = length - skip;
            Buffer.BlockCopy(der, position + skip, result, (part * 32) + (32 - count), count);
            position += length;
        }

        return position == der.Length ? result : null;
    }
}
