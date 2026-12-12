using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace Sonsuzdongu.AIAgent.Tools
{
    #if AIAGENT_UNITY_6_7
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // editor state must survive entering Play mode
    #endif
    static class Git
    {
        static string executable;

        static string Executable
        {
            get
            {
                if (executable != null) return executable;
                // Editors started from the Hub get a short PATH; try the usual places too.
                foreach (var candidate in new[] { "/opt/homebrew/bin/git", "/usr/local/bin/git", "/usr/bin/git" })
                    if (File.Exists(candidate)) return executable = candidate;
                return executable = "git";
            }
        }

        public static string ProjectRoot => Path.GetFullPath(Directory.GetCurrentDirectory()).TrimEnd(Path.DirectorySeparatorChar);

        public static async Task<(int code, string output)> Run(string arguments, int timeoutMs = 60000)
        {
            var start = new ProcessStartInfo
            {
                FileName = Executable,
                Arguments = arguments,
                WorkingDirectory = ProjectRoot,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            start.EnvironmentVariables["GIT_TERMINAL_PROMPT"] = "0";
            start.EnvironmentVariables["LC_ALL"] = "C";
            try
            {
                return await Task.Run(() =>
                {
                    using (var process = Process.Start(start))
                    {
                        var stdout = process.StandardOutput.ReadToEndAsync();
                        var stderr = process.StandardError.ReadToEndAsync();
                        if (!process.WaitForExit(timeoutMs))
                        {
                            try { process.Kill(); } catch { /* gone */ }
                            return (-1, "git did not finish in time");
                        }
                        return (process.ExitCode, (stdout.Result + stderr.Result).Trim());
                    }
                });
            }
            catch (Exception e)
            {
                return (-1, "git could not be started: " + e.Message);
            }
        }

        /// <summary>The repository root, or an error if the project is not in a repository.</summary>
        public static async Task<(string root, string error)> Root()
        {
            var (code, output) = await Run("rev-parse --show-toplevel");
            if (code != 0) return (null, "This project is not a git repository (or git is not installed).");
            return (Path.GetFullPath(output.Trim()).TrimEnd(Path.DirectorySeparatorChar), null);
        }
    }

    public sealed class GitStatusTool : AgentTool
    {
        public override string Name => "git_status";
        public override string Description => "Shows whether the project is a git repository, its branch, the last commit and the changed files.";
        public override JObject InputSchema => Schema();
        public override ToolRisk Risk => ToolRisk.ReadOnly;

        public override async Task<ToolResult> Run(JObject input, ToolContext context)
        {
            var (root, error) = await Git.Root();
            if (root == null) return ToolResult.Ok(error);
            var branch = (await Git.Run("branch --show-current")).output;
            var last = (await Git.Run("log -1 --oneline")).output;
            var (_, status) = await Git.Run("status --porcelain=v1 -uall -- .");
            var lines = status.Split('\n').Where(l => l.Trim().Length > 0).ToList();
            var sb = new StringBuilder();
            sb.AppendLine($"Repository: {root}{(root == Git.ProjectRoot ? " (the project folder)" : " (a folder above the project)")}");
            sb.AppendLine($"Branch: {(branch.Length == 0 ? "(detached)" : branch)}; last commit: {(last.Length == 0 ? "none" : last)}");
            sb.AppendLine(lines.Count == 0 ? "No changes." : $"{lines.Count} changed files:");
            foreach (var line in lines.Take(80)) sb.AppendLine("  " + line);
            if (lines.Count > 80) sb.AppendLine($"  … {lines.Count - 80} more");
            return ToolResult.Ok(sb.ToString());
        }
    }

    public sealed class GitCommitTool : AgentTool
    {
        public override string Name => "git_commit";
        public override string Description =>
            "Commits the project's changes to the local git repository (all changes in the project folder, or only the given paths). " +
            "Never pushes. Ask the user first with ask_user unless a standing instruction says to commit.";
        public override JObject InputSchema => Schema(
            ("message", Str("Commit message: a short summary line, optionally a blank line and details."), true),
            ("paths", Arr(Str("Project-relative path."), "Only commit these paths. Default: everything changed in the project."), false));
        public override string ApproveLabel => "Commit";
        public override string Summarize(JObject input) => Short(input.Value<string>("message"), 80);

        public override async Task<ToolResult> Run(JObject input, ToolContext context)
        {
            var (root, error) = await Git.Root();
            if (root == null) return ToolResult.Error(error);
            if (AgentSettings.Sandbox && !string.Equals(root, Git.ProjectRoot, StringComparison.Ordinal))
                return ToolResult.Error("The repository starts above the project folder, so committing would write outside the project. The sandbox does not allow that; the user can commit themselves.");

            if (input["paths"] is JArray requested)
                foreach (var p in requested.Values<string>())
                    if (Path.IsPathRooted(p) || p.Replace('\\', '/').Split('/').Contains("..") || !Sandbox.SandboxPolicy.CheckReadablePath(p, out _, out _))
                        return ToolResult.Error($"'{p}' is not a path inside the project.");
            UnityEditor.AssetDatabase.SaveAssets();
            var paths = input["paths"] is JArray list && list.Count > 0
                ? string.Join(" ", list.Values<string>().Select(p => Quote(p)))
                : ".";
            // The agent's own package never goes into the game's commits, even when it sits inside the project.
            var own = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(GitCommitTool).Assembly);
            if (own != null && own.source == UnityEditor.PackageManager.PackageSource.Embedded)
                paths += " " + Quote(":(exclude)" + own.assetPath);
            var (addCode, addOutput) = await Git.Run($"add -A -- {paths}");
            if (addCode != 0) return ToolResult.Error("git add failed: " + addOutput);

            var messageFile = Path.Combine("Library", "AIAgent", "commit-message.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(messageFile));
            File.WriteAllText(messageFile, input.Value<string>("message").Trim() + "\n");
            var (code, output) = await Git.Run($"commit -F {Quote(Path.GetFullPath(messageFile))}");
            if (code != 0)
                return output.Contains("nothing to commit") ? ToolResult.Ok("Nothing to commit.") : ToolResult.Error("git commit failed: " + output);
            var summary = (await Git.Run("log -1 --stat --oneline")).output;
            return ToolResult.Ok("Committed:\n" + (summary.Length > 3000 ? summary.Substring(0, 3000) + "\n…" : summary));
        }

        static string Quote(string s) => "\"" + s.Replace("\"", "\\\"") + "\"";
    }
}
