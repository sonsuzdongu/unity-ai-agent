using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Sonsuzdongu.AIAgent.UI
{
    /// <summary>
    /// Opens the AI Agent window once, the first time the plugin loads in a project (right after installing it), docked next
    /// to the Inspector. A marker in the project's Library remembers it, so closing the window keeps it closed.
    /// </summary>
    [InitializeOnLoad]
    static class FirstRun
    {
        static string Marker => Path.Combine("Library", "AIAgent", "window-opened");

        static FirstRun()
        {
            if (Application.isBatchMode || File.Exists(Marker)) return;
            EditorApplication.delayCall += OpenOnce;
        }

        static void OpenOnce()
        {
            if (File.Exists(Marker)) return;
            // Wait until the editor is idle (package import and compiling finish first).
            if (EditorApplication.isCompiling || EditorApplication.isUpdating || EditorApplication.isPlayingOrWillChangePlaymode)
            {
                EditorApplication.delayCall += OpenOnce;
                return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(Marker));
            File.WriteAllText(Marker, DateTime.UtcNow.ToString("o"));
            if (!EditorWindow.HasOpenInstances<AgentWindow>()) AgentWindow.Open(true);
        }
    }
}
