using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GameSystems.Management;
using MoSimCore.GameSelection;
using RobotFramework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace GameSystems.Modding
{
    /// <summary>
    /// Loads a favourites pack's robots and hands them over as a <see cref="FavoritesModpackSO"/>. A mod robot
    /// loads on its own from its mod's bundle, which takes about a second, rather than with the rest of its mod.
    /// </summary>
    public static class FavoritePackLoader
    {
        private static readonly Dictionary<string, FavoritesModpackSO> Built = new();

        /// <summary>Whether every robot in the pack is loaded already, so selecting it is quick.</summary>
        public static bool IsLoaded(RobotFavorites.Pack pack)
        {
            return pack.robots.All(robot => FindLoadedRobot(robot.robotGuid) != null);
        }

        /// <summary>
        /// Loads what the pack needs and registers it with <see cref="RobotLoader"/>. A robot whose mod is no
        /// longer installed is left out. <paramref name="onProgress"/> runs from 0 to 1.
        /// </summary>
        public static IEnumerator Load(RobotFavorites.Pack pack, Action<float> onProgress,
            Action<FavoritesModpackSO> onLoaded)
        {
            var robots = new List<RobotMetadataSO>();
            for (var i = 0; i < pack.robots.Count; i++)
            {
                var favorite = pack.robots[i];
                var robot = FindLoadedRobot(favorite.robotGuid);
                if (robot == null)
                {
                    var index = i;
                    yield return LoadRobot(favorite,
                        progress => onProgress?.Invoke((index + progress) / pack.robots.Count),
                        loaded => robot = loaded);
                }

                if (robot != null)
                {
                    robots.Add(robot);
                }
                else
                {
                    Debug.LogWarning($"[FavoritePackLoader]: '{favorite.label}' in '{pack.name}' could not be loaded; its mod may have been uninstalled.");
                }
            }

            if (!Built.TryGetValue(pack.id, out var modpack) || modpack == null)
            {
                modpack = FavoritesModpackSO.Create(pack.id);
                Built[pack.id] = modpack;
            }

            var game = SelectedGameManager.Instance?.GameOptions?.FirstOrDefault(option =>
                option != null && option.GetGuid() == pack.gameGuid);
            modpack.Fill(pack.name, game, robots);
            RobotLoader.Instance?.RegisterModpack(modpack);
            onProgress?.Invoke(1f);
            onLoaded?.Invoke(modpack);
        }

        private static RobotMetadataSO FindLoadedRobot(string robotGuid)
        {
            return RobotLoader.Instance?.LoadedRobots.FirstOrDefault(robot =>
                robot != null && robot.GetGuid() == robotGuid);
        }

        private static IEnumerator LoadRobot(RobotFavorites.Robot favorite, Action<float> onProgress,
            Action<RobotMetadataSO> onLoaded)
        {
            var modManager = Object.FindFirstObjectByType<ModManager>();
            if (modManager == null ||
                !modManager.TryFindInstalledMod(favorite.modpackGuid, out var modFolder, out var manifest))
            {
                yield break;
            }

            // Prefabs backed by the mod's scripts need its assembly in place before they deserialise.
            modManager.LoadModAssembly(modFolder, manifest);

            var bundle = ModBundles.FindLoaded(manifest.id);
            var ownsBundle = bundle == null;
            if (ownsBundle)
            {
                yield return ModBundles.OpenAsync(Path.Combine(modFolder, manifest.id),
                    progress => onProgress(progress * 0.3f), opened => bundle = opened);
                if (bundle == null)
                {
                    yield break;
                }
            }

            RobotMetadataSO robot = null;
            var assetPath = ModBundles.KnownRobots(manifest)
                .FirstOrDefault(summary => summary.guid == favorite.robotGuid)?.assetPath;
            if (!string.IsNullOrEmpty(assetPath))
            {
                var request = bundle.LoadAssetAsync<RobotMetadataSO>(assetPath);
                while (!request.isDone)
                {
                    onProgress(0.3f + request.progress * 0.7f);
                    yield return null;
                }

                robot = request.asset as RobotMetadataSO;
                if (robot != null && robot.GetGuid() != favorite.robotGuid)
                {
                    robot = null;
                }
            }

            // A mod built before manifests listed robots tells where they are only when it loads whole, so one
            // that has not loaded since it was installed or updated has to, this once.
            if (robot == null)
            {
                var request = bundle.LoadAllAssetsAsync<BaseModpackSO>();
                while (!request.isDone)
                {
                    onProgress(0.3f + request.progress * 0.7f);
                    yield return null;
                }

                var modpack = ModpackResolver.Resolve(manifest, request.allAssets.OfType<BaseModpackSO>().ToArray());
                if (modpack != null)
                {
                    ModBundles.RememberRobots(modpack, bundle);
                    robot = modpack.Robots.FirstOrDefault(candidate =>
                        candidate != null && candidate.GetGuid() == favorite.robotGuid);
                }
            }

            if (robot == null)
            {
                if (ownsBundle)
                {
                    bundle.Unload(true);
                }

                yield break;
            }

            if (ownsBundle)
            {
                ModBundles.UseGameShadersIfNeeded(bundle, manifest, manifest.name);

                // Held for the session, as the robot's audio streams from the bundle's file.
                RobotLoader.Instance?.RetainModBundle(bundle);
            }

            RobotLoader.Instance?.RegisterRobot(robot);
            onLoaded(robot);
        }
    }
}
