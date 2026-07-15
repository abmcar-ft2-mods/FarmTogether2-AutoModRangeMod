using System;
using System.IO;
using Xunit;

namespace FarmTogether2.AutoModRangeMod;

public sealed class RuntimeCompatibilityTests
{
    [Fact]
    public void MatchingFingerprintsAreAccepted()
    {
        RuntimeCompatibilityResult result = RuntimeCompatibility.Evaluate(
            BinaryFingerprintObservation.Available(
                "GameAssembly.dll",
                "game",
                RuntimeCompatibility.ExpectedGameAssemblySha256),
            BinaryFingerprintObservation.Available(
                "global-metadata.dat",
                "metadata",
                RuntimeCompatibility.ExpectedGlobalMetadataSha256),
            RuntimeCompatibility.ExpectedGameAssemblySha256,
            RuntimeCompatibility.ExpectedGlobalMetadataSha256);

        Assert.True(result.IsCompatible, result.Message);
        Assert.Contains(RuntimeCompatibility.SupportedSteamBuild, result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void MismatchedFingerprintFailsClosed()
    {
        RuntimeCompatibilityResult result = RuntimeCompatibility.Evaluate(
            BinaryFingerprintObservation.Available(
                "GameAssembly.dll",
                "game",
                new string('0', 64)),
            BinaryFingerprintObservation.Available(
                "global-metadata.dat",
                "metadata",
                RuntimeCompatibility.ExpectedGlobalMetadataSha256),
            RuntimeCompatibility.ExpectedGameAssemblySha256,
            RuntimeCompatibility.ExpectedGlobalMetadataSha256);

        Assert.False(result.IsCompatible);
        Assert.Contains("GameAssembly.dll", result.Message, StringComparison.Ordinal);
        Assert.Contains("does not match", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void MissingFileFailsClosed()
    {
        RuntimeCompatibilityResult result = RuntimeCompatibility.Evaluate(
            BinaryFingerprintObservation.Available(
                "GameAssembly.dll",
                "game",
                RuntimeCompatibility.ExpectedGameAssemblySha256),
            BinaryFingerprintObservation.Missing("global-metadata.dat", "metadata"),
            RuntimeCompatibility.ExpectedGameAssemblySha256,
            RuntimeCompatibility.ExpectedGlobalMetadataSha256);

        Assert.False(result.IsCompatible);
        Assert.Contains("global-metadata.dat", result.Message, StringComparison.Ordinal);
        Assert.Contains("was not found", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ReadFailureFailsClosed()
    {
        RuntimeCompatibilityResult result = RuntimeCompatibility.Evaluate(
            BinaryFingerprintObservation.ReadFailure(
                "GameAssembly.dll",
                "game",
                "IOException: sharing violation"),
            BinaryFingerprintObservation.Available(
                "global-metadata.dat",
                "metadata",
                RuntimeCompatibility.ExpectedGlobalMetadataSha256),
            RuntimeCompatibility.ExpectedGameAssemblySha256,
            RuntimeCompatibility.ExpectedGlobalMetadataSha256);

        Assert.False(result.IsCompatible);
        Assert.Contains("could not fingerprint GameAssembly.dll", result.Message, StringComparison.Ordinal);
        Assert.Contains("IOException", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FileVerifierHashesBothInputs()
    {
        using var files = RuntimeFiles.Create("game-binary", "metadata");

        RuntimeCompatibilityResult result = RuntimeCompatibility.VerifyFiles(
            files.GameAssemblyPath,
            files.MetadataPath,
            "509a64c1606a8ac3fccc1e6ebba7f462d7a8a9ad80899e9069fe5b7bdf55b0f9",
            "45447b7afbd5e544f7d0f1df0fccd26014d9850130abd3f020b89ff96b82079f");

        Assert.True(result.IsCompatible, result.Message);
    }

    private sealed class RuntimeFiles : IDisposable
    {
        private RuntimeFiles(string root)
        {
            Root = root;
            GameAssemblyPath = Path.Combine(root, "GameAssembly.dll");
            MetadataPath = Path.Combine(root, "global-metadata.dat");
        }

        internal string Root { get; }
        internal string GameAssemblyPath { get; }
        internal string MetadataPath { get; }

        internal static RuntimeFiles Create(string gameAssembly, string metadata)
        {
            var files = new RuntimeFiles(Path.Combine(
                Path.GetTempPath(),
                "FarmTogether2.AutoModRangeMod.Tests",
                Guid.NewGuid().ToString("N")));
            Directory.CreateDirectory(files.Root);
            File.WriteAllText(files.GameAssemblyPath, gameAssembly);
            File.WriteAllText(files.MetadataPath, metadata);
            return files;
        }

        public void Dispose()
        {
            if (Directory.Exists(Root))
                Directory.Delete(Root, recursive: true);
        }
    }
}
