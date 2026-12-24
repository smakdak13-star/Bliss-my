using System;
using System.IO;
using System.Linq;
using BepInEx;
using BepInEx.Unity.IL2CPP;

namespace Bliss.Core
{
    using Paths = BepInEx.Paths;

    [BepInPlugin(Guid, "Bliss", "1.0.0")]
    [BepInDependency(SptCore, BepInDependency.DependencyFlags.HardDependency)]
    [BepInDependency(SptSinglePlayer, BepInDependency.DependencyFlags.HardDependency)]
    public sealed class Plugin : BasePlugin
    {
        public const string Guid = "com.bliss.plugin";
        private const string SptCore = "com.sptushonka.core";
        private const string SptSinglePlayer = "com.sptushonka.singleplayer";

        private static readonly string[] SptAssemblies = { "SPTushonka.Core", "SPTushonka.SinglePlayer", "SPTushonka.Reflection" };

        internal const int GameBuild = 48982;   // SPT 5.0.0

        public static Plugin Instance { get; private set; }

        public override void Load()
        {
            Instance = this;
            Core.Log.Init(Log);
            int build = GameVersion(out string version);
            Core.Log.Info($"Bliss starting, game {version}");

            var loaded = new System.Collections.Generic.HashSet<string>(
                AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetName().Name), StringComparer.OrdinalIgnoreCase);
            var missing = SptAssemblies.Where(n => !loaded.Contains(n)).ToArray();
            if (missing.Length > 0)
            {
                Core.Log.Error($"Bliss is for SPT (single-player Tarkov) only and SPT isn't loaded (missing {string.Join(", ", missing)}). Bliss stays off.");
                return;
            }

            if (build != GameBuild)
            {
                Core.Log.Error($"Bliss is made for game build {GameBuild} and this is {version}. Bliss stays off.");
                Block($"Bliss is off: this is a different game version.\n\nBliss is made for game build {GameBuild} and this is {version}.\nGet the Bliss version for this SPT version.");
                return;
            }

            var pluginDir = Path.GetDirectoryName(typeof(Plugin).Assembly.Location);
            BlissAssets.Load(pluginDir);
            Profiles.Init(Paths.ConfigPath);

            var runner = AddComponent<Runner>();
            Render.Overlay.Init(runner.transform);
            FeatureRegistry.Discover();
            SPTushonka.Reflection.Patching.ModulePatch.Summarise("Bliss");
            Profiles.Load();

            runner.Begin();
            Core.Log.Info("Bliss ready");
        }

        private void Block(string why) => AddComponent<Notice>().Text = why;

        private static int GameVersion(out string version)
        {
            try
            {
                var v = System.Diagnostics.FileVersionInfo.GetVersionInfo(Paths.ExecutablePath);
                version = $"{v.FileMajorPart}.{v.FileMinorPart}.{v.FileBuildPart}.{v.FilePrivatePart}";
                return v.FilePrivatePart;
            }
            catch { version = "unknown"; return -1; }
        }
    }
}
