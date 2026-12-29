using System;
using System.Collections.Generic;
using GameSystems.Management;

namespace GameSystems.Modding
{
    public static class ModpackResolver
    {
        public static string GetManifestGuid(ModpackManifest manifest)
        {
            return manifest?.modpack?.metadataGuid?.Trim();
        }

        public static BaseModpackSO Resolve(ModpackManifest manifest,
            IEnumerable<BaseModpackSO> modpacks)
        {
            var manifestGuid = GetManifestGuid(manifest);
            if (string.IsNullOrWhiteSpace(manifestGuid) || modpacks == null)
            {
                return null;
            }

            foreach (var modpack in modpacks)
            {
                if (modpack != null &&
                    string.Equals(modpack.GetGuid(), manifestGuid, StringComparison.OrdinalIgnoreCase))
                {
                    return modpack;
                }
            }

            return null;
        }

        public static bool IsLoaded(ModpackManifest manifest, IEnumerable<BaseModpackSO> loadedModpacks)
        {
            return ResolveLoaded(manifest, loadedModpacks) != null;
        }

        public static BaseModpackSO ResolveLoaded(ModpackManifest manifest,
            IEnumerable<BaseModpackSO> loadedModpacks)
        {
            var manifestGuid = GetManifestGuid(manifest);
            if (string.IsNullOrWhiteSpace(manifestGuid) || loadedModpacks == null)
            {
                return null;
            }

            foreach (var modpack in loadedModpacks)
            {
                if (modpack != null &&
                    string.Equals(modpack.GetGuid(), manifestGuid, StringComparison.OrdinalIgnoreCase))
                {
                    return modpack;
                }
            }

            return null;
        }
    }
}
