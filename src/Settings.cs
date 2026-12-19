using System;
using System.IO;
using Microsoft.Win32;

namespace Mundaiis
{
    internal sealed class Settings
    {
        public int Density = 1;              // 0 Light, 1 Moderate, 2 Heavy, 3 Blizzard
        public int Wind = 1;                 // 0 Calm, 1 Breezy, 2 Gusty
        public bool PileOnWindows = true;
        public bool PileOnTaskbar = true;
        public bool Shoveler = true;
        public bool Tree = true;             // pine trees sprouting now and then along the snowy bottom of each screen...
        public bool WindowTrees = true;      // ...and on snowy windows too
        public bool Lights = true;           // Christmas lights on each snowy window: its top corners, and its top edge in between
        public bool Snowballs = true;        // moving the mouse pointer through a pile rolls up a snowball
        public bool HideInFullscreen = true;
        public bool HideFromCapture = false;
        public bool Wallpaper = false;       // the living wallpaper: the desktop's background is a blocky land that follows the clock...
        public string Scene = "";            // ...and which land: "" the meadow Mundaiis draws itself, or the name of another (see Scenes)
        public bool MovingClouds = true;     // ...and whether its clouds drift across the sky as one looks (see LiveSky)
        public int SunPath = 0;              // ...and which way its sun and moon go: 0 in an arch across the picture, 1 overhead from east to west, 2 up straight ahead and overhead (see Daylight)
        public bool Paused = false;
        public bool Welcomed = false;
        public string Language = "";         // the menu's language: "en" English, "es" Spanish, "" the one Windows is in (Spanish, or else English)

        internal static string Folder
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Mundaiis"); }
        }

        static string FilePath { get { return Path.Combine(Folder, "settings.ini"); } }

        public static Settings Load()
        {
            var s = new Settings();
            try
            {
                if (!File.Exists(FilePath)) return s;
                foreach (string line in File.ReadAllLines(FilePath))
                {
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = line.Substring(0, eq).Trim();
                    string val = line.Substring(eq + 1).Trim();
                    switch (key)
                    {
                        case "Density": s.Density = ParseInt(val, 1, 0, 3); break;
                        case "Wind": s.Wind = ParseInt(val, 1, 0, 2); break;
                        case "PileOnWindows": s.PileOnWindows = val == "1"; break;
                        case "PileOnTaskbar": s.PileOnTaskbar = val == "1"; break;
                        case "Shoveler": s.Shoveler = val == "1"; break;
                        case "Tree": s.Tree = val == "1"; break;
                        case "WindowTrees": s.WindowTrees = val == "1"; break;
                        case "Lights": s.Lights = val == "1"; break;
                        case "Snowballs": s.Snowballs = val == "1"; break;
                        case "HideInFullscreen": s.HideInFullscreen = val == "1"; break;
                        case "HideFromCapture": s.HideFromCapture = val == "1"; break;
                        case "Wallpaper": s.Wallpaper = val == "1"; break;
                        case "Scene": s.Scene = val; break;
                        case "MovingClouds": s.MovingClouds = val == "1"; break;
                        case "SunPath": s.SunPath = ParseInt(val, 0, 0, 2); break;
                        case "Paused": s.Paused = val == "1"; break;
                        case "Welcomed": s.Welcomed = val == "1"; break;
                        case "Language": s.Language = val == "en" || val == "es" ? val : ""; break;
                    }
                }
            }
            catch (Exception) { }
            return s;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Folder);
                File.WriteAllLines(FilePath, new[]
                {
                    "Density=" + Density,
                    "Wind=" + Wind,
                    "PileOnWindows=" + Flag(PileOnWindows),
                    "PileOnTaskbar=" + Flag(PileOnTaskbar),
                    "Shoveler=" + Flag(Shoveler),
                    "Tree=" + Flag(Tree),
                    "WindowTrees=" + Flag(WindowTrees),
                    "Lights=" + Flag(Lights),
                    "Snowballs=" + Flag(Snowballs),
                    "HideInFullscreen=" + Flag(HideInFullscreen),
                    "HideFromCapture=" + Flag(HideFromCapture),
                    "Wallpaper=" + Flag(Wallpaper),
                    "Scene=" + Scene,
                    "MovingClouds=" + Flag(MovingClouds),
                    "SunPath=" + SunPath,
                    "Paused=" + Flag(Paused),
                    "Welcomed=" + Flag(Welcomed),
                    "Language=" + Language,
                });
            }
            catch (Exception) { }
        }

        static string Flag(bool b) { return b ? "1" : "0"; }

        static int ParseInt(string s, int fallback, int min, int max)
        {
            int v;
            if (!int.TryParse(s, out v)) return fallback;
            return Math.Max(min, Math.Min(max, v));
        }

        const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunValueName = "Mundaiis";

        public static bool StartWithWindows
        {
            get
            {
                try
                {
                    using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKeyPath))
                        return k != null && k.GetValue(RunValueName) != null;
                }
                catch (Exception) { return false; }
            }
            set
            {
                try
                {
                    using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKeyPath))
                    {
                        if (value) k.SetValue(RunValueName, "\"" + System.Windows.Forms.Application.ExecutablePath + "\"");
                        else k.DeleteValue(RunValueName, false);
                    }
                }
                catch (Exception) { }
            }
        }

        /// Mundaiis was set to start with Windows, then moved to another folder (or the copy that was set to is
        /// gone): from now on it starts from here, so the setting keeps working. (Another copy that's still
        /// there keeps it.)
        public static void KeepStartupWorking()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
                {
                    string was = k == null ? null : k.GetValue(RunValueName) as string;
                    if (was == null || File.Exists(was.Trim().Trim('"'))) return;
                    k.SetValue(RunValueName, "\"" + System.Windows.Forms.Application.ExecutablePath + "\"");
                }
            }
            catch (Exception) { }
        }
    }
}
