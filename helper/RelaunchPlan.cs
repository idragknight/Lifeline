using System.Text.Json;
using System.Text.Json.Serialization;

namespace LifelineHelper;

/// <summary>
/// Snapshot of everything the helper needs to relaunch after an update:
/// the host process (exe + args), every client (exe + args), and the
/// version of the staged plugin DLL. Written by the old helper, read by
/// the handoff helper spawned to perform the relaunch.
/// </summary>
internal sealed class RelaunchPlan
{
    [JsonPropertyName("hostPid")]       public int HostPid { get; set; }
    [JsonPropertyName("hostExe")]       public string HostExe { get; set; } = "";
    [JsonPropertyName("hostArgs")]      public List<string> HostArgs { get; set; } = new();
    [JsonPropertyName("clients")]       public List<ClientEntry> Clients { get; set; } = new();
    [JsonPropertyName("stagedVersion")] public string? StagedVersion { get; set; }
    [JsonPropertyName("createdAt")]     public string CreatedAt { get; set; } = "";

    private static readonly JsonSerializerOptions s_json = new() { WriteIndented = true };

    public void Save(string path)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(path, JsonSerializer.Serialize(this, s_json));
    }

    public static RelaunchPlan? Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            return JsonSerializer.Deserialize<RelaunchPlan>(File.ReadAllText(path));
        }
        catch { return null; }
    }
}

internal sealed class ClientEntry
{
    [JsonPropertyName("pid")]  public int Pid { get; set; }
    [JsonPropertyName("exe")]  public string Exe { get; set; } = "";
    [JsonPropertyName("args")] public List<string> Args { get; set; } = new();
}
