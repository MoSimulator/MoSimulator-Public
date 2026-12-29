using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.InputSystem;

namespace MoSimCore.Settings
{
    /// <summary>
    /// Named sets of keybinds, so each player in split screen, or each person who uses the machine, can have
    /// their own. A profile holds keyboard and controller binds alike, for each game. The default profile is the
    /// binds players had before there were profiles, and can't be deleted.
    /// </summary>
    public static class BindingProfiles
    {
        /// <summary>The default profile. Every other profile is known by its name.</summary>
        public const string Default = "";

        public const string DefaultDisplayName = "Default Profile";
        public const int MaxNameLength = 24;

        /// <summary>
        /// The binding group every player's robot uses, and the one the keybind settings edit. Each player's
        /// binds come from their profile, so the actions' other groups, from when split screen gave the second
        /// controller binds of its own, go unused.
        /// </summary>
        public const string Group = "Robot 1";

        /// <summary>Where profiles are kept: the settings file, so they sync through Steam Cloud with it.</summary>
        public interface IStore
        {
            IReadOnlyList<string> CustomProfiles { get; }
            string EditingProfile { get; set; }
            string ReadOverrides(string gameGuid, string profile);
            void WriteOverrides(string gameGuid, string profile, string json);
            void Create(string profile);
            void Delete(string profile);
            DriveTuning ReadTuning(string profile, bool controller);
            void WriteTuning(string profile, bool controller, DriveTuning tuning);
        }

        public static IStore Store { get; set; }

        /// <summary>Raised with a profile whose binds or tuning changed, or that was made or deleted.</summary>
        public static event Action<string> Changed;

        /// <summary>Every profile, the default first.</summary>
        public static List<string> All()
        {
            return new[] { Default }.Concat(Store?.CustomProfiles ?? Array.Empty<string>()).ToList();
        }

        public static bool Exists(string profile)
        {
            return string.IsNullOrEmpty(profile) ||
                   (Store?.CustomProfiles ?? Array.Empty<string>()).Contains(profile, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>The profile by this name, or the default one if there is none: it may have been deleted.</summary>
        public static string Resolve(string profile)
        {
            return (Store?.CustomProfiles ?? Array.Empty<string>())
                .FirstOrDefault(name => string.Equals(name, profile, StringComparison.OrdinalIgnoreCase)) ?? Default;
        }

        public static string DisplayName(string profile)
        {
            var resolved = Resolve(profile);
            return resolved == Default ? DefaultDisplayName : resolved;
        }

        /// <summary>The profile the keybind settings show and change.</summary>
        public static string Editing
        {
            get => Resolve(Store?.EditingProfile);
            set
            {
                if (Store != null) Store.EditingProfile = Resolve(value);
            }
        }

        /// <summary>Why a name can't be used for a new profile, or null if it can.</summary>
        public static string ProblemWithName(string name)
        {
            name = name?.Trim() ?? string.Empty;
            if (name.Length == 0) return "Please enter a profile name.";
            if (name.Length > MaxNameLength) return $"Please use at most {MaxNameLength} characters.";
            if (Exists(name) || string.Equals(name, DefaultDisplayName, StringComparison.OrdinalIgnoreCase))
                return "That profile's name is already in use.";
            return null;
        }

        public static bool Create(string name)
        {
            if (Store == null || ProblemWithName(name) != null) return false;

            name = name.Trim();
            Store.Create(name);
            Changed?.Invoke(name);
            return true;
        }

        public static void Delete(string profile)
        {
            var resolved = Resolve(profile);
            if (Store == null || resolved == Default) return;

            Store.Delete(resolved);
            Changed?.Invoke(resolved);
        }

        public static string Read(string gameGuid, string profile)
        {
            return Store?.ReadOverrides(gameGuid, Resolve(profile)) ?? string.Empty;
        }

        /// <summary>Saves a profile's binds for one game. A profile deleted meanwhile is left deleted.</summary>
        public static void Write(string gameGuid, string profile, string json)
        {
            if (Store == null || !Exists(profile)) return;

            profile = Resolve(profile);
            json ??= string.Empty;
            if (Read(gameGuid, profile) == json) return;

            Store.WriteOverrides(gameGuid, profile, json);
            Changed?.Invoke(profile);
        }

        /// <summary>A copy of how a profile drives, on controllers or on the keyboard.</summary>
        public static DriveTuning Tuning(string profile, bool controller)
        {
            return Store?.ReadTuning(Resolve(profile), controller)?.Copy() ?? new DriveTuning();
        }

        /// <summary>Saves how a profile drives, on controllers or on the keyboard.</summary>
        public static void WriteTuning(string profile, bool controller, DriveTuning tuning)
        {
            if (Store == null || tuning == null || !Exists(profile)) return;

            profile = Resolve(profile);
            tuning = tuning.Copy();
            tuning.Clamp();
            Store.WriteTuning(profile, controller, tuning);
            Changed?.Invoke(profile);
        }

        /// <summary>Puts a profile's binds for a game onto actions, in place of any binds already there.</summary>
        public static void Apply(InputActionAsset actions, string gameGuid, string profile)
        {
            if (actions == null) return;

            actions.RemoveAllBindingOverrides();
            var json = SettingsAccess.SanitizeBindingOverridesJson(Read(gameGuid, profile), out _);
            if (string.IsNullOrEmpty(json)) return;

            try
            {
                actions.LoadBindingOverridesFromJson(json);
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[BindingProfiles]: Could not apply '{DisplayName(profile)}': {exception.Message}");
            }
        }
    }
}
