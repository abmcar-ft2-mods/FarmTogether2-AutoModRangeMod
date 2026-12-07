using System;
using System.IO;
using System.Security;
using System.Security.Cryptography;

namespace FarmTogether2.AutoModRangeMod
{
    internal enum BinaryFingerprintStatus
    {
        Available,
        Missing,
        ReadFailure,
    }

    internal readonly struct BinaryFingerprintObservation
    {
        private BinaryFingerprintObservation(
            string displayName,
            string path,
            BinaryFingerprintStatus status,
            string? sha256,
            string? failure)
        {
            DisplayName = displayName ?? throw new ArgumentNullException(nameof(displayName));
            Path = path ?? throw new ArgumentNullException(nameof(path));
            Status = status;
            Sha256 = sha256;
            Failure = failure;
        }

        internal string DisplayName { get; }
        internal string Path { get; }
        internal BinaryFingerprintStatus Status { get; }
        internal string? Sha256 { get; }
        internal string? Failure { get; }

        internal static BinaryFingerprintObservation Available(
            string displayName,
            string path,
            string sha256)
        {
            if (string.IsNullOrWhiteSpace(sha256))
                throw new ArgumentException("A fingerprint is required.", nameof(sha256));

            return new BinaryFingerprintObservation(
                displayName,
                path,
                BinaryFingerprintStatus.Available,
                sha256,
                null);
        }

        internal static BinaryFingerprintObservation Missing(string displayName, string path)
        {
            return new BinaryFingerprintObservation(
                displayName,
                path,
                BinaryFingerprintStatus.Missing,
                null,
                null);
        }

        internal static BinaryFingerprintObservation ReadFailure(
            string displayName,
            string path,
            string failure)
        {
            if (string.IsNullOrWhiteSpace(failure))
                throw new ArgumentException("A read failure description is required.", nameof(failure));

            return new BinaryFingerprintObservation(
                displayName,
                path,
                BinaryFingerprintStatus.ReadFailure,
                null,
                failure);
        }
    }

    internal readonly struct RuntimeCompatibilityResult
    {
        internal RuntimeCompatibilityResult(bool isCompatible, string message)
        {
            IsCompatible = isCompatible;
            Message = message ?? throw new ArgumentNullException(nameof(message));
        }

        internal bool IsCompatible { get; }
        internal string Message { get; }
    }

    internal static class RuntimeCompatibility
    {
        internal const string SupportedSteamBuild = "26706497";
        internal const string ExpectedGameAssemblySha256 =
            "59e12cfc960591d0636584f77d2d3befa14f26a394628a16f8b117f186fa2df5";
        internal const string ExpectedGlobalMetadataSha256 =
            "74c9138f2a21928f0ebb20eb61fc3ea9bb7b7e5a70867af0e58cbd970294788c";

        internal static RuntimeCompatibilityResult VerifyCurrentGame(
            string gameRootPath,
            string gameDataPath)
        {
            return VerifyFiles(
                Path.Combine(gameRootPath, "GameAssembly.dll"),
                Path.Combine(gameDataPath, "il2cpp_data", "Metadata", "global-metadata.dat"),
                ExpectedGameAssemblySha256,
                ExpectedGlobalMetadataSha256);
        }

        internal static RuntimeCompatibilityResult VerifyFiles(
            string gameAssemblyPath,
            string metadataPath,
            string expectedGameAssemblySha256,
            string expectedMetadataSha256)
        {
            BinaryFingerprintObservation gameAssembly = ObserveFile(
                "GameAssembly.dll",
                gameAssemblyPath);
            BinaryFingerprintObservation metadata = ObserveFile(
                "global-metadata.dat",
                metadataPath);

            return Evaluate(
                gameAssembly,
                metadata,
                expectedGameAssemblySha256,
                expectedMetadataSha256);
        }

        internal static RuntimeCompatibilityResult Evaluate(
            BinaryFingerprintObservation gameAssembly,
            BinaryFingerprintObservation metadata,
            string expectedGameAssemblySha256,
            string expectedMetadataSha256)
        {
            string? gameAssemblyFailure = DescribeFailure(
                gameAssembly,
                expectedGameAssemblySha256);
            string? metadataFailure = DescribeFailure(
                metadata,
                expectedMetadataSha256);

            if (gameAssemblyFailure == null && metadataFailure == null)
            {
                return new RuntimeCompatibilityResult(
                    true,
                    $"binary fingerprints match supported Steam build {SupportedSteamBuild}");
            }

            string message = gameAssemblyFailure == null
                ? metadataFailure!
                : metadataFailure == null
                    ? gameAssemblyFailure
                    : $"{gameAssemblyFailure}; {metadataFailure}";
            return new RuntimeCompatibilityResult(false, message);
        }

        private static BinaryFingerprintObservation ObserveFile(string displayName, string path)
        {
            if (!File.Exists(path))
                return BinaryFingerprintObservation.Missing(displayName, path);

            try
            {
                return BinaryFingerprintObservation.Available(
                    displayName,
                    path,
                    ComputeSha256(path));
            }
            catch (Exception failure) when (
                failure is IOException ||
                failure is UnauthorizedAccessException ||
                failure is SecurityException ||
                failure is CryptographicException)
            {
                return BinaryFingerprintObservation.ReadFailure(
                    displayName,
                    path,
                    $"{failure.GetType().Name}: {failure.Message}");
            }
        }

        private static string? DescribeFailure(
            BinaryFingerprintObservation observation,
            string expectedSha256)
        {
            switch (observation.Status)
            {
                case BinaryFingerprintStatus.Missing:
                    return $"{observation.DisplayName} was not found at '{observation.Path}'";

                case BinaryFingerprintStatus.ReadFailure:
                    return $"could not fingerprint {observation.DisplayName} at '{observation.Path}': {observation.Failure}";

                case BinaryFingerprintStatus.Available:
                    if (!string.Equals(observation.Sha256, expectedSha256, StringComparison.OrdinalIgnoreCase))
                    {
                        return
                            $"{observation.DisplayName} SHA-256 {observation.Sha256} does not match " +
                            $"supported Steam build {SupportedSteamBuild}";
                    }

                    return null;

                default:
                    throw new ArgumentOutOfRangeException(nameof(observation), observation.Status, "Unknown fingerprint status.");
            }
        }

        private static string ComputeSha256(string path)
        {
            using SHA256 sha256 = SHA256.Create();
            using FileStream stream = File.OpenRead(path);
            return Convert.ToHexString(sha256.ComputeHash(stream)).ToLowerInvariant();
        }
    }
}
