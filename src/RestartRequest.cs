using System.Text.Json.Serialization;

namespace Lifeline;

// Keep this schema byte-identical in:
//   src/RestartRequest.cs        (plugin — writer)
//   helper/RestartRequest.cs     (helper — reader)
internal sealed class RestartRequest
{
    [JsonPropertyName("v")]                     public int Version { get; set; } = 2;
    [JsonPropertyName("action")]                public string Action { get; set; } = "restart";
    [JsonPropertyName("pid")]                   public int Pid { get; set; }
    [JsonPropertyName("exe")]                   public string Exe { get; set; } = "";
    [JsonPropertyName("args")]                  public string[] Args { get; set; } = Array.Empty<string>();
    [JsonPropertyName("reason")]                public string Reason { get; set; } = "";
    [JsonPropertyName("writtenAt")]             public string WrittenAt { get; set; } = "";
    [JsonPropertyName("username")]              public string Username { get; set; } = "";

    // v1.0.5: script state captured BEFORE anything touches the manager. The helper
    // uses these to inject --run-script / --load-script / --script-options-storage
    // when the original launch didn't have them.
    [JsonPropertyName("loadedScript")]          public string? LoadedScript { get; set; }
    [JsonPropertyName("scriptWasRunning")]      public bool ScriptWasRunning { get; set; }
    [JsonPropertyName("scriptOptionsStorage")]  public string? ScriptOptionsStorage { get; set; }

    // v1.1.0: helper waits for network connectivity before relaunching, so a modal
    // triggered during an outage doesn't boot a new client into a dead link.
    [JsonPropertyName("pingTarget")]            public string? PingTarget { get; set; }
    [JsonPropertyName("pingWaitMaxSec")]        public int PingWaitMaxSec { get; set; }
    [JsonPropertyName("pingIntervalSec")]       public int PingIntervalSec { get; set; }
    [JsonPropertyName("pingTimeoutMs")]         public int PingTimeoutMs { get; set; }

    // v1.2.2: active VibeSkua palette captured when the update starts, so the
    // WinForms helper window matches the plugin's settings window.
    [JsonPropertyName("theme")]                 public RestartTheme? Theme { get; set; }

    public string FileName => $"{Pid}.restart.json";
    public string? StagingDir { get; set; }
}

// Keep this schema byte-identical to helper/RestartRequest.cs in the helper project.
internal sealed class RestartTheme
{
    [JsonPropertyName("background")]      public string Background { get; set; } = "";
    [JsonPropertyName("backgroundAlt")]   public string BackgroundAlt { get; set; } = "";
    [JsonPropertyName("surface")]         public string Surface { get; set; } = "";
    [JsonPropertyName("surfaceAlt")]      public string SurfaceAlt { get; set; } = "";
    [JsonPropertyName("panelHover")]      public string PanelHover { get; set; } = "";
    [JsonPropertyName("border")]          public string Border { get; set; } = "";
    [JsonPropertyName("text")]            public string Text { get; set; } = "";
    [JsonPropertyName("muted")]           public string Muted { get; set; } = "";
    [JsonPropertyName("accent")]          public string Accent { get; set; } = "";
    [JsonPropertyName("accentHover")]     public string AccentHover { get; set; } = "";
    [JsonPropertyName("accentPressed")]   public string AccentPressed { get; set; } = "";
    [JsonPropertyName("accentForeground")] public string AccentForeground { get; set; } = "";
    [JsonPropertyName("success")]         public string Success { get; set; } = "";
    [JsonPropertyName("warning")]         public string Warning { get; set; } = "";
    [JsonPropertyName("danger")]          public string Danger { get; set; } = "";
    [JsonPropertyName("isDark")]          public bool IsDark { get; set; } = true;
}

/// <summary>
/// Snapshot of the script manager's state at the moment recovery starts.
/// Captured before any recovery action so it reflects what the account was
/// actually doing when the blip hit.
/// </summary>
internal readonly record struct RestartContext(
    string? LoadedScript,
    bool ScriptWasRunning,
    string? ScriptOptionsStorage);
