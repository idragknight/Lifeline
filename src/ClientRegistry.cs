using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Skua.Core.Interfaces;
using Skua.Core.Models;

namespace Lifeline;

// Each child client periodically writes its launch context here so the detached
// updater can relaunch EVERY active client after an update, not just the one
// that triggered it. Files are read by the helper as RestartRequest objects.
internal static class ClientRegistry
{
    private static string Dir => Path.Combine(ClientFileSources.SkuaDIR, "lifeline", "clients");

    public static void WriteSelf(IScriptInterface? bot)
    {
        try
        {
            if (ProcessKind.IsHost || bot is null) return;

            string? loaded = null;
            bool running = false;
            try { loaded = bot.Manager.LoadedScript; running = bot.Manager.ScriptRunning; } catch { }

            string? storage = null;
            try
            {
                PropertyInfo? overrideProp = bot.Manager.GetType()
                    .GetProperty("OverrideStorage", BindingFlags.Public | BindingFlags.Instance);
                if (overrideProp?.GetValue(bot.Manager) is string s && !string.IsNullOrEmpty(s))
                    storage = s;
            }
            catch { }
            try { if (string.IsNullOrEmpty(storage)) storage = bot.Manager.Config?.Storage; } catch { }

            var req = new RestartRequest
            {
                Action = "restart",
                Pid = Environment.ProcessId,
                Exe = Environment.ProcessPath ?? "",
                Args = RestartRequestWriter.StripHostArgs(Environment.GetCommandLineArgs().Skip(1)),
                Username = bot.Player?.Username ?? "",
                LoadedScript = loaded,
                ScriptWasRunning = running,
                ScriptOptionsStorage = storage,
                WrittenAt = DateTime.UtcNow.ToString("O"),
            };

            Directory.CreateDirectory(Dir);
            string path = Path.Combine(Dir, $"{Environment.ProcessId}.json");
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(req));
            File.Move(tmp, path, true);
        }
        catch { }
    }

    public static void RemoveSelf()
    {
        try { File.Delete(Path.Combine(Dir, $"{Environment.ProcessId}.json")); } catch { }
    }

    public static void PruneDead()
    {
        try
        {
            if (!Directory.Exists(Dir)) return;
            foreach (string f in Directory.GetFiles(Dir, "*.json"))
            {
                try
                {
                    string name = Path.GetFileNameWithoutExtension(f);
                    if (!int.TryParse(name, out int pid)) { File.Delete(f); continue; }
                    if (!IsAlive(pid)) File.Delete(f);
                }
                catch { }
            }
        }
        catch { }
    }

    private static bool IsAlive(int pid)
    {
        try { using Process p = Process.GetProcessById(pid); return !p.HasExited; }
        catch { return false; }
    }
}