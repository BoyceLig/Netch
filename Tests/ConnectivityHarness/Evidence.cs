using System.Text.Json;
using System.Text.Json.Serialization;
using Netch.Enums;
using Netch.Models;

namespace Netch.ConnectivityHarness;

internal sealed record ProbeSpec(string Url, int ExpectedStatus, string ExpectedBodySha256, string? Nonce = null);
internal sealed record FixtureNode(string Id, Server Server, ECoreType[]? Cores = null);
internal sealed record ProbeReceipt(string Protocol, string Nonce, string Address, int Port);

internal sealed class CheckResult
{
    public required string Name { get; init; }
    public string? NodeType { get; init; }
    public string? Core { get; init; }
    public string? FixtureId { get; set; }
    public string Status { get; set; } = "skipped";
    public string Detail { get; set; } = "No matching fixture was supplied.";
    public string? FailureCategory { get; set; }
    public int? HttpProbeAttempts { get; set; }
    public double DurationSeconds { get; set; }
    public List<StepResult> Steps { get; } = [];
}

internal sealed record StepResult(string Name, string Status, string Detail);

internal sealed class SmokeReport
{
    public int SchemaVersion { get; } = 1;
    public required string RunId { get; init; }
    public string Status { get; set; } = "fail";
    public DateTime StartedUtc { get; } = DateTime.UtcNow;
    public DateTime? CompletedUtc { get; set; }
    public required string AssemblyPath { get; init; }
    public required string AssemblySha256 { get; init; }
    public string? LoadedAssemblySha256 { get; set; }
    public required string OutputPath { get; init; }
    public required string StartupPath { get; init; }
    public string? ManifestSha256 { get; init; }
    public bool Elevated { get; set; }
    public bool ModeTestsEnabled { get; init; }
    public int ExpectedNodeTypes { get; set; }
    public int ExpectedSupportedCells { get; set; }
    public List<CheckResult> Checks { get; } = [];
    public List<string> Limitations { get; } = [];
    public string? Error { get; set; }
}

internal sealed record SandboxMarker(string RunId, string OutputPath, string AssemblyPath,
    string AssemblySha256, string? ManifestPath, string? ManifestSha256, bool EnableModeTests,
    string ProbeExecutable);

internal sealed class EvidenceException(string message) : Exception(message);

internal sealed class ProbeReadException(string category, Exception inner) : IOException(category, inner)
{
    public string Category { get; } = category;
}

internal static class Evidence
{
    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true, Converters = { new JsonStringEnumConverter() }
    };

    public static void Pass(CheckResult result, string name, string detail) =>
        result.Steps.Add(new(name, "pass", detail));

    public static void Require([System.Diagnostics.CodeAnalysis.DoesNotReturnIf(false)] bool condition, string message)
    {
        if (!condition) throw new EvidenceException(message);
    }
}
