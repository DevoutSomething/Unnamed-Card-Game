using System;
using System.Diagnostics;
using System.IO;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace Game.Cards.EditorTools
{
    /// <summary>
    /// Runs tools/gen_packs.py, which turns tools/packs/catalog.py into
    /// Assets/Scripts/Core/Packs/PackCatalog.Generated.cs. Unity then
    /// recompiles on its own — packs are plain C# classes, so there is nothing
    /// to bake and this is NOT part of Import All.
    ///
    /// Exactly the same as running the script from a terminal; it's here so
    /// changing a pack never requires leaving the editor. See
    /// docs/MAKING_PACKS.md.
    /// </summary>
    public static class PackPipeline
    {
        const string ScriptPath = "tools/gen_packs.py";

        /// <summary>The project folder — the parent of Assets/, and the working
        /// directory the script expects.</summary>
        static string ProjectRoot =>
            Path.GetFullPath(Path.Combine(Application.dataPath, ".."));

        [MenuItem("Cards/Pipeline/Generate Packs", priority = 40)]
        public static void GeneratePacks()
        {
            if (!TryRun(ScriptPath, out string output, out string error, out int exitCode))
                return;

            if (exitCode == 0)
            {
                Debug.Log($"[PackPipeline] {output.Trim()}");
                AssetDatabase.Refresh();   // picks up the regenerated .cs and recompiles
            }
            else
            {
                // The generator prints every problem it found and writes nothing,
                // so the whole of stderr is the useful part.
                Debug.LogError($"[PackPipeline] gen_packs.py failed (exit {exitCode}):\n" +
                               $"{error.Trim()}\n{output.Trim()}");
            }
        }

        [MenuItem("Cards/Pipeline/Validate Packs", priority = 41)]
        public static void ValidatePacks()
        {
            if (!TryRun($"{ScriptPath} --check", out string output, out string error, out int exitCode))
                return;

            if (exitCode == 0) Debug.Log($"[PackPipeline] {output.Trim()}");
            else Debug.LogError($"[PackPipeline] packs have problems:\n{error.Trim()}\n{output.Trim()}");
        }

        /// <summary>
        /// Runs python with the given arguments from the project root. False if
        /// python couldn't be launched at all — reported with the reason rather
        /// than failing silently, since that's the one failure a menu item
        /// can't otherwise explain.
        /// </summary>
        static bool TryRun(string arguments, out string output, out string error, out int exitCode)
        {
            output = error = string.Empty;
            exitCode = -1;

            var startInfo = new ProcessStartInfo
            {
                FileName = "python",
                Arguments = arguments,
                WorkingDirectory = ProjectRoot,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };

            try
            {
                using (var process = Process.Start(startInfo))
                {
                    if (process == null)
                    {
                        Debug.LogError("[PackPipeline] could not start python.");
                        return false;
                    }
                    output = process.StandardOutput.ReadToEnd();
                    error = process.StandardError.ReadToEnd();
                    process.WaitForExit();
                    exitCode = process.ExitCode;
                    return true;
                }
            }
            catch (Exception exception)
            {
                Debug.LogError("[PackPipeline] could not run python - is it on your PATH? " +
                               $"Run `python {arguments}` from {ProjectRoot} instead.\n{exception.Message}");
                return false;
            }
        }
    }
}
