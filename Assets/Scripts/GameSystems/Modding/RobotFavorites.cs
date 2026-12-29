using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GameSystems.Management;
using UnityEngine;

namespace GameSystems.Modding
{
    /// <summary>
    /// The player's packs of favourite robots: up to six each, drawn from any of one game's modpacks. The mod
    /// browser lists them after that game's base packs, and selecting one loads just its robots.
    /// </summary>
    public static class RobotFavorites
    {
        /// <summary>One robot in a pack, at the version it was saved with. A pack holds a robot only once.</summary>
        [Serializable]
        public class Robot
        {
            public string robotGuid;
            public int variantIndex;
            public int teamNumber;
            public string label;

            /// <summary>The modpack it came from, which is where its mod is found when it has to load.</summary>
            public string modpackGuid;
        }

        [Serializable]
        public class Pack
        {
            public string id;
            public string name;
            public string gameGuid;
            public List<Robot> robots = new();

            public bool IsFull => robots.Count >= BaseModpackSO.MaxRobots;

            public bool Contains(string robotGuid, int variantIndex)
            {
                return robots.Any(robot => robot.robotGuid == robotGuid && robot.variantIndex == variantIndex);
            }
        }

        [Serializable]
        private class SaveFile
        {
            public List<Pack> packs = new();
        }

        private static SaveFile _saved;
        private static SaveFile Saved => _saved ??= Read();

        public const int MaxNameLength = 32;

        /// <summary>Raised after any pack is created, changed or deleted.</summary>
        public static event Action Changed;

        private static string FilePath => Path.Combine(Application.persistentDataPath, "RobotFavorites.json");

        /// <summary>Every pack, oldest first.</summary>
        public static IReadOnlyList<Pack> Packs => Saved.packs;

        public static IReadOnlyList<Pack> PacksFor(string gameGuid)
        {
            return Packs.Where(pack => pack.gameGuid == gameGuid).ToList();
        }

        public static Pack Find(string packId)
        {
            return string.IsNullOrEmpty(packId) ? null : Packs.FirstOrDefault(pack => pack.id == packId);
        }

        public static bool IsFavorite(string robotGuid, int variantIndex)
        {
            return Packs.Any(pack => pack.Contains(robotGuid, variantIndex));
        }

        /// <summary>
        /// "[Game] Favorites", or the first of "[Game] Favorites 2", "3" and on that is not full yet. A robot
        /// saved without choosing a pack goes here.
        /// </summary>
        public static string DefaultPackName(string gameName, string gameGuid)
        {
            for (var number = 1;; number++)
            {
                var name = number == 1 ? $"{gameName} Favorites" : $"{gameName} Favorites {number}";
                var pack = FindByName(name, gameGuid);
                if (pack == null || !pack.IsFull)
                {
                    return name;
                }
            }
        }

        /// <summary>
        /// Whether this is one of the packs robots are saved to by default, "[Game] Favorites" or an overflow of it.
        /// Deleting one is offered as clearing it, as the save popup offers it by name whether or not it exists.
        /// </summary>
        public static bool IsDefault(Pack pack, string gameName)
        {
            var defaultName = $"{gameName} Favorites";
            return pack.name.Equals(defaultName, StringComparison.OrdinalIgnoreCase) ||
                   pack.name.StartsWith(defaultName + " ", StringComparison.OrdinalIgnoreCase) &&
                   int.TryParse(pack.name.Substring(defaultName.Length + 1), out _);
        }

        public static Pack FindByName(string name, string gameGuid)
        {
            return Packs.FirstOrDefault(pack => pack.gameGuid == gameGuid &&
                                                string.Equals(pack.name, name, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Why a name can't be used for a new pack, or null if it can.</summary>
        public static string ProblemWithName(string name, string gameGuid)
        {
            name = name?.Trim() ?? string.Empty;
            if (name.Length == 0) return "Please enter a pack name.";
            return FindByName(name, gameGuid) != null ? "That pack's name is already in use." : null;
        }

        /// <summary>Adds a robot to the named pack, making the pack if there is none by that name yet.</summary>
        public static void Add(string packName, string gameGuid, Robot robot)
        {
            var pack = FindByName(packName, gameGuid);
            if (pack == null)
            {
                pack = new Pack { id = Guid.NewGuid().ToString(), name = packName.Trim(), gameGuid = gameGuid };
                Saved.packs.Add(pack);
            }

            Add(pack, robot);
        }

        /// <summary>Adds a robot to a pack, or moves it to this version if the pack already has another.</summary>
        public static void Add(Pack pack, Robot robot)
        {
            var existing = pack.robots.FindIndex(saved => saved.robotGuid == robot.robotGuid);
            if (existing >= 0)
            {
                pack.robots[existing] = robot;
            }
            else if (!pack.IsFull)
            {
                pack.robots.Add(robot);
            }

            Save();
        }

        /// <summary>Takes a robot out of a pack. A pack left empty is deleted, as it has nothing to select.</summary>
        public static void Remove(Pack pack, string robotGuid)
        {
            pack.robots.RemoveAll(robot => robot.robotGuid == robotGuid);
            if (pack.robots.Count == 0)
            {
                Saved.packs.Remove(pack);
            }

            Save();
        }

        public static void Delete(Pack pack)
        {
            Saved.packs.Remove(pack);
            Save();
        }

        private static SaveFile Read()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    return JsonUtility.FromJson<SaveFile>(File.ReadAllText(FilePath)) ?? new SaveFile();
                }
            }
            catch (Exception exception) when (exception is IOException || exception is ArgumentException)
            {
                Debug.LogWarning($"[RobotFavorites]: Could not read '{FilePath}': {exception.Message}");
            }

            return new SaveFile();
        }

        /// <summary>
        /// Writes through a temporary file, so the real one is only replaced once a complete copy exists. Steam
        /// Cloud syncs this file, so a truncated one left by a crash would lose the favourites on every machine.
        /// </summary>
        private static void Save()
        {
            var tempPath = FilePath + ".tmp";
            try
            {
                File.WriteAllText(tempPath, JsonUtility.ToJson(Saved, true));
                if (File.Exists(FilePath))
                {
                    File.Replace(tempPath, FilePath, null);
                }
                else
                {
                    File.Move(tempPath, FilePath);
                }
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
            {
                Debug.LogWarning($"[RobotFavorites]: Could not save '{FilePath}': {exception.Message}");
            }

            Changed?.Invoke();
        }
    }
}
