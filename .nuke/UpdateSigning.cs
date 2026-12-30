namespace Build;

/// <summary>Signs and verifies exact manifest bytes with OpenSSL's Ed25519 implementation.</summary>
static class UpdateSigning
{
    internal const string PrivateKeyVariable = "GAYA_UPDATE_SIGNING_KEY";
    internal const string PublicKeyVariable = "GAYA_UPDATE_PUBLIC_KEY";

    internal static void Sign(string manifest, string signature, string privateKey, string publicKey)
    {
        var scratch = Directory.CreateTempSubdirectory("gaya-update-key-");
        try
        {
            var key = Path.Combine(scratch.FullName, "private.der");
            File.WriteAllBytes(key, Convert.FromBase64String(privateKey));
            var raw = Path.Combine(scratch.FullName, "signature");
            var result = Run("openssl", "pkeyutl", "-sign", "-rawin", "-keyform", "DER", "-passin", "pass:", "-inkey", key,
                "-in", manifest, "-out", raw);
            if (result.ExitCode != 0 || new FileInfo(raw).Length != 64)
            {
                throw new InvalidOperationException("Could not sign the manifest with an Ed25519 private key.");
            }

            var encoded = Path.Combine(scratch.FullName, "signature.base64");
            File.WriteAllText(encoded, Convert.ToBase64String(File.ReadAllBytes(raw)) + "\n");
            Verify(manifest, encoded, publicKey);
            File.Copy(encoded, signature, overwrite: true);
        }
        finally
        {
            scratch.Delete(recursive: true);
        }
    }

    internal static void Verify(string manifest, string signature, string publicKey)
    {
        var key = Convert.FromBase64String(publicKey);
        var raw = Convert.FromBase64String(File.ReadAllText(signature));
        // RFC 8410 SubjectPublicKeyInfo for Ed25519, followed by the 32-byte public key.
        if (key.Length != 44 || !key.AsSpan().StartsWith(Convert.FromHexString("302A300506032B6570032100"))
            || raw.Length != 64)
        {
            throw new FormatException("Expected an Ed25519 public key and a 64-byte signature.");
        }

        var scratch = Directory.CreateTempSubdirectory("gaya-update-verify-");
        try
        {
            var keyPath = Path.Combine(scratch.FullName, "public.der");
            var rawPath = Path.Combine(scratch.FullName, "signature");
            File.WriteAllBytes(keyPath, key);
            File.WriteAllBytes(rawPath, raw);
            var result = Run("openssl", "pkeyutl", "-verify", "-rawin", "-keyform", "DER", "-pubin",
                "-inkey", keyPath, "-in", manifest, "-sigfile", rawPath);
            if (result.ExitCode != 0)
            {
                throw new InvalidOperationException("The update manifest signature is invalid.");
            }
        }
        finally
        {
            scratch.Delete(recursive: true);
        }
    }

    internal static (int ExitCode, string Output, string Error) Run(string command, params string[] args)
    {
        var start = new ProcessStartInfo(command) { RedirectStandardOutput = true, RedirectStandardError = true };
        start.Environment.Remove(PrivateKeyVariable);
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException($"Could not start {command}.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        return (process.ExitCode, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult());
    }
}
