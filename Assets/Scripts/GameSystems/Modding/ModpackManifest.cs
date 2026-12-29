namespace GameSystems.Modding
{
    [System.Serializable]
    public class ModpackManifest
    {
        public string id;
        public string name;
        public string version;
        public string author;
        public string description;
        public int gameYear;

        /// <summary>Name of the GameOption asset this modpack targets. Disambiguates games sharing a year.</summary>
        public string gameId;
        public string gameName;
        public string gameType;

        public string modDll;

        /// <summary>Editor platform the bundle was built on (Application.platform), blank on older builds.</summary>
        public string buildHost;

        public ModpackEntry modpack;

        /// <summary>
        /// The pack's robots and where each is in the bundle, written at build time so the game can list them and
        /// load one alone without opening the whole mod. Empty on mods built before it was added: the game learns
        /// those by loading the mod once.
        /// </summary>
        public ModBundles.RobotSummary[] robots;
    }

    [System.Serializable]
    public class ModpackEntry
    {
        public string metadataGuid;
        public string metadataName;
    }
}