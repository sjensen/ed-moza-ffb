using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace EdMoza.AvaloniaUI.ViewModels
{
    /// <summary>
    /// Persistence for the multi-config "profile" feature (t_40ff8d10). A profile is
    /// a named, full SDD-8 config snapshot stored as <c>&lt;profilesDir&gt;/&lt;name&gt;.json</c>.
    /// It also owns the ACTIVE-profile marker (a small <c>&lt;profilesDir&gt;/.active</c>
    /// file holding the last-loaded profile name) so a selected profile survives an
    /// app restart and the first run without any marker still falls back to
    /// config.json / defaults.
    /// </summary>
    public sealed class ProfileStore
    {
        private const string ActiveMarkerFileName = ".active";

        /// <summary>Default profiles directory (a per-user writable home, not the
        /// install dir — a Program Files CWD is read-only for the unprivileged app,
        /// see t_efd0c8a1). Follows the same resolver as config.json so profiles
        /// never collide with the read-only binaries.</summary>
        public static string DefaultDirectory() => ConfigPaths.ProfilesDirectory();

        private readonly string _dir;

        public ProfileStore(string? directory)
        {
            _dir = string.IsNullOrWhiteSpace(directory) ? DefaultDirectory() : directory!;
        }

        public string DirectoryPath => _dir;

        /// <summary>Absolute path the named profile would be stored at (for banner/display).</summary>
        public string PathFor(string name) => Path.Combine(_dir, name.Trim() + ".json");

        private string ActiveMarkerPath => Path.Combine(_dir, ActiveMarkerFileName);

        /// <summary>
        /// Whether a profile name is safe to use as a file name: non-empty, no path
        /// separators, not "."/"..", and only characters that are safe on every OS.
        /// </summary>
        public static bool IsValidName(string? name, out string error)
        {
            error = "";
            if (string.IsNullOrWhiteSpace(name))
            {
                error = "Profile name cannot be empty";
                return false;
            }
            var trimmed = name.Trim();
            if (trimmed == "." || trimmed == "..")
            {
                error = "Profile name cannot be '.' or '..'";
                return false;
            }
            if (trimmed.Length > 64)
            {
                error = "Profile name is too long (max 64 characters)";
                return false;
            }
            foreach (var c in trimmed)
            {
                if (char.IsLetterOrDigit(c) || c == ' ' || c == '-' || c == '_' || c == '.') continue;
                error = "Profile name may only contain letters, digits, spaces, '-', '_' or '.'";
                return false;
            }
            if (trimmed.Any(c => c == Path.DirectorySeparatorChar || c == Path.AltDirectorySeparatorChar || c == ':' || c == '*'))
            {
                error = "Profile name cannot contain path separators or reserved characters";
                return false;
            }
            return true;
        }

        /// <summary>Sorted list of saved profile names (no .json extension).</summary>
        public IReadOnlyList<string> ListProfileNames()
        {
            if (!Directory.Exists(_dir)) return Array.Empty<string>();
            return Directory.EnumerateFiles(_dir, "*.json", SearchOption.TopDirectoryOnly)
                .Where(f => !f.EndsWith(ActiveMarkerFileName + ".json", StringComparison.OrdinalIgnoreCase))
                .Select(Path.GetFileNameWithoutExtension)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .Select(n => n!)
                .ToArray();
        }

        public bool Exists(string name)
        {
            if (!IsValidName(name, out _)) return false;
            return File.Exists(PathFor(name.Trim()));
        }

        /// <summary>Persist a named profile snapshot. Throws on disk errors.</summary>
        public void Save(string name, string json)
        {
            if (!IsValidName(name, out var err))
                throw new ArgumentException(err);
            Directory.CreateDirectory(_dir);
            File.WriteAllText(PathFor(name.Trim()), json);
        }

        /// <summary>Read a named profile's JSON, or null when it does not exist.</summary>
        public string? Load(string name)
        {
            if (!Exists(name)) return null;
            try { return File.ReadAllText(PathFor(name.Trim())); }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        /// <summary>Delete a profile. Returns false if it did not exist.</summary>
        public bool Delete(string name)
        {
            if (!Exists(name)) return false;
            try { File.Delete(PathFor(name.Trim())); return true; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        /// <summary>Record which profile is now the ACTIVE one (survives restarts).</summary>
        public void SetActiveProfile(string name)
        {
            if (!IsValidName(name, out _)) return;
            Directory.CreateDirectory(_dir);
            File.WriteAllText(ActiveMarkerPath, name.Trim());
        }

        /// <summary>Clear the active-profile marker (e.g. the active profile was deleted).</summary>
        public void ClearActiveProfile()
        {
            try { if (File.Exists(ActiveMarkerPath)) File.Delete(ActiveMarkerPath); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        /// <summary>Name of the last-selected active profile, or null when none is set
        /// (first run / no marker / marker points at a now-missing profile).</summary>
        public string? ActiveProfile()
        {
            if (!File.Exists(ActiveMarkerPath)) return null;
            string name;
            try { name = File.ReadAllText(ActiveMarkerPath).Trim(); }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            if (!Exists(name)) return null;   // marker references a deleted profile → treat as none
            return name;
        }
    }
}