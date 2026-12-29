using System.Collections.Generic;
using GameSystems.Management;
using MoSimCore.GameSelection;
using RobotFramework;
using UnityEngine;

namespace GameSystems.Modding
{
    /// <summary>
    /// A favourites pack as the robot select menus see it: a modpack made at runtime from robots that each
    /// belong to a modpack of their own. Its guid is the favourites pack's id, so a selection of it is saved
    /// and restored like any other.
    /// </summary>
    public class FavoritesModpackSO : BaseModpackSO
    {
        private GameOption _game;
        private string _packId;

        public override GameOption GameOption => _game;

        public override string GetGuid() => _packId;

        public static FavoritesModpackSO Create(string packId)
        {
            var modpack = CreateInstance<FavoritesModpackSO>();
            modpack._packId = packId;

            // Nothing in a scene refers to it, so it would otherwise go when unused assets are unloaded.
            modpack.hideFlags = HideFlags.DontUnloadUnusedAsset;
            return modpack;
        }

        public void Fill(string packName, GameOption game, List<RobotMetadataSO> robots)
        {
            _game = game;
            name = packName;
            SetContents(packName, "Favorites", string.Empty, robots);
        }
    }
}
