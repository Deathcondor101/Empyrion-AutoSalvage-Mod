// =====================================================================
// Empyrion - Galactic Survival - AutoSalvage Mod (Dedicated Server-RFE2)
// By Deathcondor
// =====================================================================
using Eleon;
using Eleon.Modding;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace SalvageMod
{
    public class DeepSalvageEstimate
    {
        public string StructureName;
        public int Blocks;
        public int Devices;
        public float Fuel;
        public float Oxygen;
        public float Pentaxid;
        public string SalvageCoreBlockName = "";
        public int IntactDevicesRecovered = 0;
        public SalvageModDedi.SalvageTierStats AppliedTier;
        public Dictionary<string, int> Loot = [with(StringComparer.OrdinalIgnoreCase)];
        public Dictionary<string, int> Components = [with(StringComparer.OrdinalIgnoreCase)];
    }

    public class SalvageRewardPackage
    {
        public int SteelPlates;
        public int Motors;
        public int Electronics;
        public int Computers;
        public int Fuel;
        public int Oxygen;
        public int Pentaxid;
        public Dictionary<string, int> Loot = [];
    }

    public class SalvageJob
    {
        public int PlayerEntityId;
        public int SalvagerStructureId;
        public VectorInt3 SalvagerBlockPos;
        public int TargetStructureId;
        public string TargetStructureName;
        public ulong StartTick;
        public ulong EndTick;
        public SalvageRewardPackage PendingRewards;
    }

    public class SalvageModDedi : IMod, ModInterface
    {
        private IModApi modApi;
        private ModGameAPI legacyModApi;

        // =====================================================================
        // SHARED CONFIG & TIER DEFINITIONS
        // =====================================================================
        public class SalvageTierStats
        {
            public int TierLevel = 1;
            public string TierName = "Mk1";
            public float Efficiency = 0.50f;
            public float SpeedMultiplier = 1.0f;
            public float ScanRange = 500f;
            public float WholeDeviceChance = 0.05f;
            public int DroneCount = 1;
        }

        private float SalvageEfficiency = 0.50f;
        private int ScanTimeoutSeconds = 60;
        private bool RemoveWreckOnComplete = true;
        private string DronePrefabName = "ScraperDrone_Blue";
        private float DroneFlySpeed = 35.0f;
        private float SalvageSpeedMultiplier = 1.0f;
        private float StackSizeMultiplier = 0f; // 0 = auto-detect (2.0 for Reforged Eden, 1.0 for Vanilla)
        private bool EnableSalvageBeamEffects = true;
        private string SalvageZapEffectName = "Eden_SectorLightsTest";
        private int SalvageEffectDurationTicks = 12;

        private readonly SalvageTierStats mk0ConstructionStats = new()
        {
            TierLevel = 0,
            TierName = "UNDER CONSTRUCTION",
            Efficiency = 0f,
            SpeedMultiplier = 0f,
            ScanRange = 0f,
            WholeDeviceChance = 0f,
            DroneCount = 0
        };

        private readonly SalvageTierStats[] tierConfigs =
        [
            new() { TierLevel = 1, TierName = "Mk1", Efficiency = 0.50f, SpeedMultiplier = 1.00f, ScanRange = 500f,  WholeDeviceChance = 0.05f, DroneCount = 1 },
            new() { TierLevel = 2, TierName = "Mk2", Efficiency = 0.65f, SpeedMultiplier = 1.25f, ScanRange = 650f,  WholeDeviceChance = 0.12f, DroneCount = 3 },
            new() { TierLevel = 3, TierName = "Mk3", Efficiency = 0.80f, SpeedMultiplier = 1.50f, ScanRange = 800f,  WholeDeviceChance = 0.20f, DroneCount = 6 },
            new() { TierLevel = 4, TierName = "Mk4", Efficiency = 1.00f, SpeedMultiplier = 2.00f, ScanRange = 1000f, WholeDeviceChance = 0.30f, DroneCount = 12 }
        ];

        private string[] mk2TurretPatterns = ["TurretMSDrill", "TurretMSTool", "TurretMSMulti", "TurretMSDeconstruct", "Salvage", "ToolTurret"];
        private string[] mk2CpuPatterns = ["CPUExtenderSmall", "CPUExtenderBasic", "CPUExtenderT2", "CPUExtenderCVT2", "CPUExtenderBAT2"];
        private string[] mk3RadarPatterns = ["DetectorCV", "DetectorBA", "Radar", "Sensor"];
        private string[] mk3CpuPatterns = ["CPUExtenderMedium", "CPUExtenderImproved", "CPUExtenderT3", "CPUExtenderCVT3", "CPUExtenderBAT3"];
        private string[] mk4DronePatterns = ["DroneBay", "DroneLaunchPad", "Drone"];
        private string[] mk4CpuPatterns = ["CPUExtenderLarge", "CPUExtenderAdvanced", "CPUExtenderT4", "CPUExtenderCVT4", "CPUExtenderBAT4", "AuxCore", "Eden_AuxCore"];
        private readonly System.Random salvageRng = new();
        private int SteelPlatesPerBlock = 2;
        private float FuelRecoveryMultiplier = 1.0f;
        private float OxygenRecoveryMultiplier = 1.0f;
        private float PentaxidRecoveryMultiplier = 1.0f;
        private float FuelUnitsPerCell = 50f;
        private float OxygenUnitsPerBottle = 250f;
        private readonly int MinimumRecoveredItemStacks = 1;
        private string GetModDirectory()
        {
            return Path.Combine(modApi.Application.GetPathFor(AppFolder.Mod), "SalvageMod");
        }

        // =====================================================================
        // IMod LIFECYCLE
        // =====================================================================
        private const string NET_CHANNEL = "SalvageModDedi";

        public void Init(IModApi modApi)
        {
            this.modApi = modApi;
            modApi.Log($"[SALVAGE] Init - Mode: {modApi.Application.Mode}");

            if (modApi.Application.Mode == ApplicationMode.DedicatedServer)
            {
                modApi.Network.RegisterReceiverForPlayfieldPackets(OnDediPacketReceived);
            }
            else if (modApi.Application.Mode == ApplicationMode.PlayfieldServer)
            {
                LoadConfiguration();
                modApi.Network.RegisterReceiverForDediPackets(OnPlayfieldPacketReceived);
                modApi.Network.RegisterReceiverForPlayfieldPackets(OnPlayfieldPacketReceived);
                modApi.Application.OnPlayfieldLoaded += OnPlayfieldLoaded;
                modApi.Application.Update += OnPlayfieldUpdate;
            }
        }

        public void Shutdown()
        {
            if (modApi.Application.Mode == ApplicationMode.PlayfieldServer)
            {
                foreach (var kvp in shipConsoles)
                    DespawnConsoleDrones(kvp.Value);

                modApi.Application.OnPlayfieldLoaded -= OnPlayfieldLoaded;
                modApi.Application.Update -= OnPlayfieldUpdate;
            }
            CleanupExpiredZapEffects(ulong.MaxValue);
            modApi.Log($"[SALVAGE] Shutdown - Mode: {modApi.Application.Mode}");
        }

        // =====================================================================
        // DEDICATED SERVER SIDE (ModInterface Legacy Bridge)
        // =====================================================================
        private PlayerInfo currentPlayer;
        private bool pendingScan = false;
        private bool pendingTargets = false;
        private bool pendingSelect = false;
        private bool pendingStart = false;
        private int selectedStructureId = -1;
        private string selectedStructureName = "";
        private bool salvageRunning = false;
        private DateTime salvageStartTime;
        private readonly int salvageDurationSeconds;
        private string runningTargetName = "";
        private int runningTargetId = -1;
        private bool rewardsReady = false;
        private string runningPlayfield = "";

        public void Game_Start(ModGameAPI legacyModApi)
        {
            this.legacyModApi = legacyModApi;
        }

        public void Game_Exit()
        {
        }

        public void Game_Update()
        {
            if (!salvageRunning)
                return;

            double elapsed = (DateTime.UtcNow - salvageStartTime).TotalSeconds;
            if (elapsed < salvageDurationSeconds)
                return;

            salvageRunning = false;
            rewardsReady = true;
            SendDepositRequestToPlayfield();
        }

        public void Game_Event(CmdId eventId, ushort seqNr, object data)
        {
            if (eventId == CmdId.Event_Player_Info)
            {
                currentPlayer = (PlayerInfo)data;
                if (pendingScan)
                {
                    pendingScan = false;
                    legacyModApi.Game_Request(CmdId.Request_GlobalStructure_List, 0, null);
                }
                return;
            }

            if (eventId == CmdId.Event_GlobalStructure_List)
            {
                if (currentPlayer == null)
                    return;

                var gsl = (GlobalStructureList)data;
                string pf = currentPlayer.playfield;
                if (!gsl.globalStructures.ContainsKey(pf))
                    return;

                var structures = gsl.globalStructures[pf];

                if (pendingSelect)
                {
                    pendingSelect = false;
                    foreach (var structure in structures)
                    {
                        if (structure.factionId != currentPlayer.entityId)
                            continue;

                        selectedStructureId = structure.id;
                        selectedStructureName = structure.name;
                        return;
                    }
                    return;
                }

                if (pendingTargets)
                {
                    pendingTargets = false;
                    return;
                }

                if (pendingStart)
                {
                    pendingStart = false;
                    foreach (var structure in structures)
                    {
                        if (structure.id != selectedStructureId)
                            continue;
                        salvageRunning = true;
                        runningTargetId = structure.id;
                        runningTargetName = structure.name;
                        rewardsReady = false;
                        salvageStartTime = DateTime.UtcNow;
                        runningPlayfield = currentPlayer.playfield;
                        return;
                    }
                    return;
                }
            }
            if (eventId != CmdId.Event_ChatMessage)
                return;
            var chat = (ChatInfo)data;
            if (string.IsNullOrWhiteSpace(chat.msg))
                return;
            string cmd = chat.msg.Trim();
            if (cmd.Equals("salvage targets", StringComparison.OrdinalIgnoreCase))
            {
                if (currentPlayer == null) { pendingTargets = true; return; }
                pendingTargets = true;
                legacyModApi.Game_Request(CmdId.Request_GlobalStructure_List, 0, null);
            }
            else if (cmd.Equals("salvage select", StringComparison.OrdinalIgnoreCase))
            {
                if (currentPlayer == null) return;
                pendingSelect = true;
                legacyModApi.Game_Request(CmdId.Request_GlobalStructure_List, 0, null);
            }
            else if (cmd.Equals("salvage estimate", StringComparison.OrdinalIgnoreCase))
            {
                if (currentPlayer == null) { pendingScan = true; return; }
                legacyModApi.Game_Request(CmdId.Request_GlobalStructure_List, 0, null);
            }
            else if (cmd.Equals("salvage start", StringComparison.OrdinalIgnoreCase))
            {
                if (selectedStructureId == -1 || salvageRunning)
                    return;
                pendingStart = true;
                legacyModApi.Game_Request(CmdId.Request_GlobalStructure_List, 0, null);
            }
            else if (cmd.Equals("salvage status", StringComparison.OrdinalIgnoreCase))
            {
                if (!salvageRunning)
                    return;
                double elapsed = (DateTime.UtcNow - salvageStartTime).TotalSeconds;
                double pct = Math.Min(100, elapsed / salvageDurationSeconds * 100);
                double rem = Math.Max(0, salvageDurationSeconds - elapsed);
                modApi.Log($"[SALVAGE-DEDI] STATUS: {runningTargetName} | {pct:0.0}% ({rem:0}s remaining)");
            }
            else if (cmd.Equals("salvage rewards", StringComparison.OrdinalIgnoreCase))
            {
                modApi.Log(rewardsReady
                ? "[SALVAGE-DEDI] Rewards deposited into your Automated Salvager!"
                : "[SALVAGE-DEDI] NO COMPLETED SALVAGE REWARDS");
            }
        }
        private void SendDepositRequestToPlayfield()
        {
            try
            {
                int playerId = currentPlayer != null ? currentPlayer.entityId : -1;
                if (playerId == -1 || string.IsNullOrEmpty(runningPlayfield))
                    return;
                byte[] payload;
                using (var ms = new MemoryStream())
                using (var writer = new BinaryWriter(ms))
                {
                    writer.Write("DEPOSIT_SALVAGE");
                    writer.Write(playerId);
                    writer.Write(runningTargetId);
                    payload = ms.ToArray();
                }
                var pfServers = modApi.Application.GetPfServerInfos();
                if (pfServers == null || pfServers.Count == 0)
                    return;
                foreach (var kvp in pfServers)
                {
                    foreach (string pfName in kvp.Value)
                    {
                        if (pfName.Equals(runningPlayfield, StringComparison.OrdinalIgnoreCase))
                        {
                            modApi.Network.SendToPlayfieldServer(NET_CHANNEL, pfName, payload);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                modApi.Log($"[SALVAGE-DEDI] NETWORK SEND ERROR: {ex}");
            }
        }
        private void OnDediPacketReceived(string channel, string playfieldName, byte[] data)
        {
            if (channel != NET_CHANNEL)
                return;
            using var ms = new MemoryStream(data);
            using var reader = new BinaryReader(ms);
            string reply = reader.ReadString();
            modApi.Log($"[SALVAGE-DEDI] Reply from {playfieldName}: {reply}");
        }
        // =====================================================================
        // PLAYFIELD SERVER SIDE
        // =====================================================================
        private IPlayfield currentPlayfield;
        private readonly Dictionary<int, string> idToName = [];
        private readonly Dictionary<string, int> nameToId = [with(StringComparer.OrdinalIgnoreCase)];
        private bool mappingLoaded = false;
        private SalvageJob activeJob;
        private DeepSalvageEstimate lastEstimate;
        private readonly List<KeyValuePair<ulong, IEntity>> pendingScans = [];
        private void LoadConfiguration()
        {
            try
            {
                string modDir = GetModDirectory();
                Directory.CreateDirectory(modDir);
                string path = Path.Combine(modDir, "SalvageConfig.yaml");
                if (!File.Exists(path))
                {
                    modApi.Log("[SALVAGE-PF] CONFIG NOT FOUND - USING DEFAULTS");
                    return;
                }
                string[] lines = File.ReadAllLines(path);
                string section = "";
                int currentTierIdx = -1;
                foreach (string rawLine in lines)
                {
                    string trimmed = rawLine.Split('#')[0].Trim();
                    if (string.IsNullOrEmpty(trimmed))
                        continue;
                    if (trimmed == "Salvage:") { section = "Salvage"; currentTierIdx = -1; continue; }
                    if (trimmed == "Resources:") { section = "Resources"; currentTierIdx = -1; continue; }
                    if (trimmed == "Modules:") { section = "Modules"; currentTierIdx = -1; continue; }
                    if (section == "Modules")
                    {
                        if (trimmed == "Mk1:") { currentTierIdx = 0; continue; }
                        if (trimmed == "Mk2:") { currentTierIdx = 1; continue; }
                        if (trimmed == "Mk3:") { currentTierIdx = 2; continue; }
                        if (trimmed == "Mk4:") { currentTierIdx = 3; continue; }
                        if (currentTierIdx >= 0 && currentTierIdx < 4 && trimmed.Contains(":"))
                        {
                            string[] parts = trimmed.Split(':');
                            string k = parts[0].Trim();
                            string v = parts[1].Trim();
                            if (k == "Efficiency" && float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out float teff))
                                tierConfigs[currentTierIdx].Efficiency = teff;
                            else if (k == "SpeedMultiplier" && float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out float spd))
                                tierConfigs[currentTierIdx].SpeedMultiplier = Math.Max(0.1f, spd);
                            else if (k == "ScanRange" && float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out float rng))
                                tierConfigs[currentTierIdx].ScanRange = Math.Max(100f, rng);
                            else if (k == "WholeDeviceChance" && float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out float wdc))
                                tierConfigs[currentTierIdx].WholeDeviceChance = Math.Max(0f, Math.Min(1f, wdc));
                            else if (k == "DroneCount" && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int dc))
                                tierConfigs[currentTierIdx].DroneCount = Math.Max(1, Math.Min(24, dc));
                            else if (k == "TurretBlocks") mk2TurretPatterns = SplitCsv(v);
                            else if (k == "RadarBlocks") mk3RadarPatterns = SplitCsv(v);
                            else if (k == "DroneBayBlocks") mk4DronePatterns = SplitCsv(v);
                            else if (k == "CpuBlocks")
                            {
                                if (currentTierIdx == 1) mk2CpuPatterns = SplitCsv(v);
                                else if (currentTierIdx == 2) mk3CpuPatterns = SplitCsv(v);
                                else if (currentTierIdx == 3) mk4CpuPatterns = SplitCsv(v);
                            }
                        }
                        continue;
                    }
                    if (section == "Salvage" && trimmed.StartsWith("Efficiency:"))
                    {
                        if (float.TryParse(trimmed.Split(':')[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float eff))
                        {
                            SalvageEfficiency = eff;
                            tierConfigs[0].Efficiency = eff;
                        }
                    }
                    //else if (trimmed.StartsWith("DurationSecondsPerBlock:"))
                    //    DurationSecondsPerBlock = float.Parse(trimmed.Split(':')[1].Trim(), CultureInfo.InvariantCulture);
                    //else if (trimmed.StartsWith("MinimumDurationSeconds:"))
                    //    MinimumDurationSeconds = int.Parse(trimmed.Split(':')[1].Trim(), CultureInfo.InvariantCulture);
                    else if (trimmed.StartsWith("SteelPlatesPerBlock:"))
                        SteelPlatesPerBlock = int.Parse(trimmed.Split(':')[1].Trim(), CultureInfo.InvariantCulture);
                    //else if (trimmed.StartsWith("MotorsPerDevice:"))
                    //    MotorsPerDevice = int.Parse(trimmed.Split(':')[1].Trim(), CultureInfo.InvariantCulture);
                    //else if (trimmed.StartsWith("ElectronicsPerDevice:"))
                    //    ElectronicsPerDevice = int.Parse(trimmed.Split(':')[1].Trim(), CultureInfo.InvariantCulture);
                    //else if (trimmed.StartsWith("ComputersPerDevice:"))
                    //    ComputersPerDevice = int.Parse(trimmed.Split(':')[1].Trim(), CultureInfo.InvariantCulture);
                    else if (trimmed.StartsWith("FuelRecoveryMultiplier:"))
                        FuelRecoveryMultiplier = float.Parse(trimmed.Split(':')[1].Trim(), CultureInfo.InvariantCulture);
                    else if (trimmed.StartsWith("OxygenRecoveryMultiplier:"))
                        OxygenRecoveryMultiplier = float.Parse(trimmed.Split(':')[1].Trim(), CultureInfo.InvariantCulture);
                    else if (trimmed.StartsWith("FuelUnitsPerCell:"))
                        FuelUnitsPerCell = float.Parse(trimmed.Split(':')[1].Trim(), CultureInfo.InvariantCulture);
                    else if (trimmed.StartsWith("OxygenUnitsPerBottle:"))
                        OxygenUnitsPerBottle = float.Parse(trimmed.Split(':')[1].Trim(), CultureInfo.InvariantCulture);
                    else if (trimmed.StartsWith("PentaxidRecoveryMultiplier:"))
                        PentaxidRecoveryMultiplier = float.Parse(trimmed.Split(':')[1].Trim(), CultureInfo.InvariantCulture);
                    else if (trimmed.StartsWith("ScanTimeoutSeconds:"))
                        ScanTimeoutSeconds = int.Parse(trimmed.Split(':')[1].Trim(), CultureInfo.InvariantCulture);
                    else if (trimmed.StartsWith("RemoveWreckOnComplete:"))
                        bool.TryParse(trimmed.Split(':')[1].Trim(), out RemoveWreckOnComplete);
                    else if (trimmed.StartsWith("DronePrefab:"))
                        DronePrefabName = trimmed.Split(':')[1].Trim();
                    else if (trimmed.StartsWith("DroneFlySpeed:"))
                        DroneFlySpeed = Math.Max(5f, float.Parse(trimmed.Split(':')[1].Trim(), CultureInfo.InvariantCulture));
                    else if (trimmed.StartsWith("SalvageSpeedMultiplier:"))
                        SalvageSpeedMultiplier = Math.Max(0.05f, float.Parse(trimmed.Split(':')[1].Trim(), CultureInfo.InvariantCulture));
                    else if (trimmed.StartsWith("StackSizeMultiplier:"))
                        StackSizeMultiplier = Math.Max(0.1f, float.Parse(trimmed.Split(':')[1].Trim(), CultureInfo.InvariantCulture));
                    else if (trimmed.StartsWith("EnableSalvageBeamEffects:"))
                        bool.TryParse(trimmed.Split(':')[1].Trim(), out EnableSalvageBeamEffects);
                    else if (trimmed.StartsWith("SalvageZapEffectName:"))
                        SalvageZapEffectName = trimmed.Split(':')[1].Trim();
                    else if (trimmed.StartsWith("SalvageEffectDurationTicks:"))
                        SalvageEffectDurationTicks = Math.Max(4, Math.Min(60, int.Parse(trimmed.Split(':')[1].Trim(), CultureInfo.InvariantCulture)));

                    else if (trimmed.StartsWith("SalvageCoreBlocks:"))
                    {
                        string rawCores = trimmed.Split(':')[1].Trim();
                        if (!string.IsNullOrEmpty(rawCores))
                        {
                            salvageCoreBlockNames.Clear();
                            foreach (string c in rawCores.Split(','))
                            {
                                if (!string.IsNullOrWhiteSpace(c))
                                    salvageCoreBlockNames.Add(c.Trim());
                            }
                        }
                    }
                }
                modApi.Log($"[SALVAGE-PF] CONFIG LOADED | Drone='{DronePrefabName}' | Mk1={tierConfigs[0].Efficiency * 100:0}%, Mk2={tierConfigs[1].Efficiency * 100:0}%, Mk3={tierConfigs[2].Efficiency * 100:0}%, Mk4={tierConfigs[3].Efficiency * 100:0}%");
            }
            catch (Exception ex)
            {
                modApi.Log($"[SALVAGE-PF] CONFIG ERROR={ex}");
            }
        }
        private string[] SplitCsv(string csv)
        {
            var list = new List<string>();
            //List<string> value = [];
            //List<string> searchDirs = value;

            foreach (string s in csv.Split(','))
            {
                if (!string.IsNullOrWhiteSpace(s))
                    list.Add(s.Trim());
            }
            return [.. list];
        }
        // =====================================================================
        // CUMULATIVE HARDWARE TIER DETECTION (Mk0 - Mk4)
        // =====================================================================
        private bool HasNamedMatchingDevice(IStructure structure, string deviceCustomName, string[] allowedBlockPatterns)
        {
            EnsureBlockMappingLoaded();
            List<VectorInt3> positions = structure.GetDevicePositions(deviceCustomName);
            if (positions == null || positions.Count == 0)
                return false;
            foreach (VectorInt3 pos in positions)
            {
                IBlock block = structure.GetBlock(pos);
                int blockId = 0;
                block?.Get(out blockId, out _, out _, out _);
                if (blockId > 0 && idToName.TryGetValue(blockId, out string blockName))
                {
                    foreach (string pattern in allowedBlockPatterns)
                    {
                        if (blockName.IndexOf(pattern, StringComparison.OrdinalIgnoreCase) >= 0)
                            return true;
                    }
                }
            }
            return false;
        }
        private bool HasSalvageMonitor(IStructure structure)
        {
            List<VectorInt3> positions = structure.GetDevicePositions("SalvageMonitor");
            return positions != null && positions.Count > 0;
        }
        private bool HasSalvageControl(IStructure structure)
        {
            List<VectorInt3> positions = structure.GetDevicePositions("SalvageControl");
            return positions != null && positions.Count > 0;
        }
        private SalvageTierStats DetectShipSalvageTier(IStructure structure)
        {
            bool hasMonitor = HasSalvageMonitor(structure);
            bool hasContainer = TryFindSalvagerOnStructure(structure, out _);
            bool hasControl = HasSalvageControl(structure);
            if (!hasMonitor || !hasContainer || !hasControl)
                return mk0ConstructionStats;
            int unlockedTier = 1;
            bool hasMk2Turret = HasNamedMatchingDevice(structure, "SalvageTurret", mk2TurretPatterns);
            bool hasMk2Cpu = HasNamedMatchingDevice(structure, "SalvageCpuMk2", mk2CpuPatterns);
            if (hasMk2Turret && hasMk2Cpu)
            {
                unlockedTier = 2;
                bool hasMk3Radar = HasNamedMatchingDevice(structure, "SalvageRadar", mk3RadarPatterns);
                bool hasMk3Cpu = HasNamedMatchingDevice(structure, "SalvageCpuMk3", mk3CpuPatterns);
                if (hasMk3Radar && hasMk3Cpu)
                {
                    unlockedTier = 3;
                    bool hasMk4Drone = HasNamedMatchingDevice(structure, "SalvageDroneBay", mk4DronePatterns);
                    bool hasMk4Cpu = HasNamedMatchingDevice(structure, "SalvageCpuMk4", mk4CpuPatterns);
                    if (hasMk4Drone && hasMk4Cpu)
                        unlockedTier = 4;
                }
            }
            return tierConfigs[unlockedTier - 1];
        }
        // =====================================================================
        // ECF BLOCK / TEMPLATE / RECIPE PARSER
        // =====================================================================
        private readonly Dictionary<string, string> blockToTemplate = [with(StringComparer.OrdinalIgnoreCase)];
        private readonly Dictionary<string, string> blockToMaterial = [with(StringComparer.OrdinalIgnoreCase)];
        private readonly Dictionary<string, Dictionary<string, int>> templateInputs = [with(StringComparer.OrdinalIgnoreCase)];
        private bool recipesLoaded = false;
        private void EnsureBlockMappingLoaded()
        {
            if (mappingLoaded)
                return;
            var mapping = modApi.Application.GetBlockAndItemMapping();
            if (mapping != null)
            {
                idToName.Clear();
                nameToId.Clear();
                foreach (var kvp in mapping)
                {
                    idToName[kvp.Value] = kvp.Key;
                    nameToId[kvp.Key] = kvp.Value;
                }
                mappingLoaded = true;
                modApi.Log($"[SALVAGE-PF] Loaded {idToName.Count} block/item mappings.");
            }
        }
        private string DetectActiveScenarioName(string serverRootDir, string contentDir)
        {
            try
            {
                string[] yamlFiles =
                [
Path.Combine(serverRootDir, "dedicated_EAH.yaml"),
Path.Combine(serverRootDir, "dedicated.yaml")
];
                foreach (string yaml in yamlFiles)
                {
                    if (!File.Exists(yaml))
                        continue;
                    foreach (string rawLine in File.ReadAllLines(yaml))
                    {
                        string trimmed = rawLine.Trim();
                        if (trimmed.StartsWith("CustomScenario:"))
                        {
                            int commentIdx = trimmed.IndexOf('#');
                            if (commentIdx > 0)
                                trimmed = trimmed.Substring(0, commentIdx);
                            string val = trimmed.Substring("CustomScenario:".Length).Trim().Trim('"', '\'');
                        if (!string.IsNullOrEmpty(val))
                                return val;
                        }
                    }
                }
                string scenariosRoot = Path.Combine(contentDir, "Scenarios");
                if (Directory.Exists(scenariosRoot))
                {
                    foreach (string dir in Directory.GetDirectories(scenariosRoot))
                    {
                        string folderName = Path.GetFileName(dir);
                        if (folderName.IndexOf("Reforged", StringComparison.OrdinalIgnoreCase) >= 0)
                            return folderName;
                    }
                }
            }
            catch { }
            return "";
        }
        /*private bool fxEntitiesLogged = false;

        private void LogAvailableFxEntities()
        {
            if (fxEntitiesLogged)
                return;
            fxEntitiesLogged = true;

            try
            {
                string contentDir = modApi.Application.GetPathFor(AppFolder.Content);
                string serverRoot = Directory.GetParent(contentDir)?.FullName ?? "";
                string scenarioName = DetectActiveScenarioName(serverRoot, contentDir);

                string[] paths =
                [
                    Path.Combine(contentDir, "Configuration", "EClassConfig.ecf"),
            string.IsNullOrEmpty(scenarioName) ? "" : Path.Combine(contentDir, "Scenarios", scenarioName, "Configuration", "EClassConfig.ecf")
                ];

                var matches = new List<string>();
                string[] keywords = ["Beam", "Laser", "Plasma", "Bolt", "Spark", "Explosion", "Turret", "Effect", "Mine", "Pod"];

                foreach (string p in paths)
                {
                    if (string.IsNullOrEmpty(p) || !File.Exists(p))
                        continue;

                    foreach (string rawLine in File.ReadAllLines(p))
                    {
                        string line = rawLine.Trim();
                        if (line.StartsWith("{") && line.IndexOf("Entity", StringComparison.OrdinalIgnoreCase) >= 0 && line.IndexOf("Name:", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            string entName = ExtractEcfHeaderName(line);
                            if (string.IsNullOrEmpty(entName))
                                continue;

                            foreach (string kw in keywords)
                            {
                                if (entName.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0)
                                {
                                    if (!matches.Contains(entName))
                                        matches.Add(entName);
                                    break;
                                }
                            }
                        }
                    }
                }

                modApi.Log($"[V2-FX] Candidate EClassConfig entities ({matches.Count}): {string.Join(", ", matches)}");
            }
            catch (Exception ex)
            {
                modApi.Log($"[V2-FX] EClassConfig scan error: {ex.Message}");
            }
        }*/

        private readonly Dictionary<string, int> itemMaxStackSize = [with(StringComparer.OrdinalIgnoreCase)];

        private int GetMaxStackSizeForItem(int itemId)
        {
            int baseStack = 999;
            if (idToName.TryGetValue(itemId, out string itemName) &&
                itemMaxStackSize.TryGetValue(itemName, out int maxStack) &&
                maxStack > 0)
            {
                baseStack = maxStack;
            }
            float mult = StackSizeMultiplier > 0f ? StackSizeMultiplier : 1.0f;
            return Math.Max(1, (int)Math.Round(baseStack * mult));
        }


        private void EnsureBlockRecipesLoaded()
        {
            if (recipesLoaded)
                return;
            recipesLoaded = true;
            try
            {
                string contentDir = modApi.Application.GetPathFor(AppFolder.Content);
                string serverRoot = Directory.GetParent(contentDir)?.FullName ?? "";
                string scenarioName = DetectActiveScenarioName(serverRoot, contentDir);                
                List<string> searchDirs = [];
                if (!string.IsNullOrEmpty(scenarioName))
                    searchDirs.Add(Path.Combine(contentDir, "Scenarios", scenarioName, "Configuration"));
                searchDirs.Add(Path.Combine(contentDir, "Configuration"));
                searchDirs.Reverse();
                foreach (string dir in searchDirs)
                {
                    if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
                        continue;
                    string itemsPath = Path.Combine(dir, "ItemsConfig.ecf");
                    if (File.Exists(itemsPath))
                        ParseItemStackSizes(itemsPath, "Item");
                    string blocksPath = Path.Combine(dir, "BlocksConfig.ecf");
                    if (File.Exists(blocksPath))
                    {
                        ParseBlocksConfig(blocksPath);
                        ParseItemStackSizes(blocksPath, "Block");                    }

                    string templatesPath = Path.Combine(dir, "Templates.ecf");
                    if (File.Exists(templatesPath))
                        ParseTemplatesConfig(templatesPath);
                }
                ResolveInheritedStackSizes();
                if (StackSizeMultiplier <= 0f)
                    StackSizeMultiplier = scenarioName.IndexOf("Reforged", StringComparison.OrdinalIgnoreCase) >= 0 ? 2.0f : 1.0f;
                modApi.Log($"[SALVAGE-PF] Stack sizes loaded: {itemMaxStackSize.Count} (SteelPlate={(itemMaxStackSize.TryGetValue("SteelPlate", out int sp) ? sp : 999)})");
                modApi.Log($"[SALVAGE-PF] Scenario='{scenarioName}' | Loaded {blockToTemplate.Count} block->template links and {templateInputs.Count} recipes.");
            }
            catch (Exception ex)
            {
                modApi.Log($"[SALVAGE-PF] RECIPE LOAD ERROR: {ex}");
            }
        }
        private string ExtractEcfHeaderName(string line)
        {
            int nameIdx = line.IndexOf("Name:", StringComparison.OrdinalIgnoreCase);
            if (nameIdx < 0)
                return null;
            string sub = line.Substring(nameIdx + 5).Trim();
            int endIdx = sub.IndexOfAny([',', '}', '#', '\t', ' ']);
            if (endIdx >= 0)
                sub = sub.Substring(0, endIdx);
            return sub.Trim().Trim('"', '\'');
        }
        private void ParseBlocksConfig(string path)
        {
            string currentBlock = null;
            int braceDepth = 0;
            foreach (string rawLine in File.ReadAllLines(path))
            {
                string line = rawLine.Trim();
                if (string.IsNullOrEmpty(line) || line.StartsWith("#") || line.StartsWith("/*"))
                    continue;
                if (line.StartsWith("{") && line.IndexOf("Block", StringComparison.OrdinalIgnoreCase) >= 0 && line.IndexOf("Name:", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    currentBlock = ExtractEcfHeaderName(line);
                    braceDepth = 1;
                    if (!string.IsNullOrEmpty(currentBlock))
                    {
                        if (!blockToTemplate.ContainsKey(currentBlock))
                            blockToTemplate[currentBlock] = currentBlock;
                        int refIdx = line.IndexOf("Ref:", StringComparison.OrdinalIgnoreCase);
                        if (refIdx >= 0)
                        {
                            string refSub = line.Substring(refIdx + 4).Trim();
                            int endIdx = refSub.IndexOfAny([',', '}', '#', '\t', ' ']);
                            if (endIdx >= 0) refSub = refSub.Substring(0, endIdx);
                            string parentBlock = refSub.Trim().Trim('"', '\'');
                        if (!string.IsNullOrEmpty(parentBlock))
                            {
                                if (blockToTemplate.TryGetValue(parentBlock, out string parentTpl))
                                    blockToTemplate[currentBlock] = parentTpl;
                                if (blockToMaterial.TryGetValue(parentBlock, out string parentMat))
                                    blockToMaterial[currentBlock] = parentMat;
                            }
                        }
                    }
                    continue;
                }
                if (currentBlock != null)
                {
                    if (line.Contains("{")) braceDepth++;
                    if (line.Contains("}")) braceDepth--;
                    if (line.StartsWith("TemplateRoot:", StringComparison.OrdinalIgnoreCase))
                    {
                        string root = line.Substring("TemplateRoot:".Length).Trim().Split('#')[0].Trim().Trim('"', '\'');
                    if (!string.IsNullOrEmpty(root))
                            blockToTemplate[currentBlock] = root;
                    }
                    else if (line.StartsWith("Material:", StringComparison.OrdinalIgnoreCase))
                    {
                        string mat = line.Substring("Material:".Length).Trim().Split('#')[0].Trim().Trim('"', '\'');
                    if (!string.IsNullOrEmpty(mat))
                            blockToMaterial[currentBlock] = mat;
                    }
                    if (braceDepth <= 0)
                        currentBlock = null;
                }
            }
        }
        private void ParseTemplatesConfig(string path)
        {
            string currentTemplate = null;
            bool inInputs = false;
            foreach (string rawLine in File.ReadAllLines(path))
            {
                string line = rawLine.Trim();
                if (string.IsNullOrEmpty(line) || line.StartsWith("#") || line.StartsWith("/*"))
                    continue;
                if (line.StartsWith("{") && line.IndexOf("Template", StringComparison.OrdinalIgnoreCase) >= 0 && line.IndexOf("Name:", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    currentTemplate = ExtractEcfHeaderName(line);
                    inInputs = false;
                    if (!string.IsNullOrEmpty(currentTemplate))
                        templateInputs[currentTemplate] = [with(StringComparer.OrdinalIgnoreCase)];
                    continue;
                }
                if (currentTemplate != null)
                {
                    if (line.IndexOf("Child Inputs", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        inInputs = true;
                        continue;
                    }
                    if (inInputs)
                    {
                        if (line.StartsWith("}"))
                        {
                            inInputs = false;
                            continue;
                        }
                        int colonIdx = line.IndexOf(':');
                        if (colonIdx > 0)
                        {
                            string itemName = line.Substring(0, colonIdx).Trim().Trim('"', '\'');
                            string qtyStr = line.Substring(colonIdx + 1).Split('#')[0].Trim();
                            if (int.TryParse(qtyStr, out int qty) && qty > 0 && nameToId.ContainsKey(itemName))
                            {
                                templateInputs[currentTemplate][itemName] = qty;
                            }
                        }
                    }
                    else if (line.StartsWith("}"))
                    {
                        currentTemplate = null;
                    }
                }
            }
        }

        private void ParseItemStackSizes(string path, string headerKeyword)
        {
            string currentName = null;

            foreach (string rawLine in File.ReadAllLines(path))
            {
                string line = rawLine.Trim();
                if (string.IsNullOrEmpty(line) || line.StartsWith("#") || line.StartsWith("/*"))
                    continue;

                if (line.StartsWith("{"))
                {
                    if (line.IndexOf(headerKeyword, StringComparison.OrdinalIgnoreCase) >= 0 &&
                        line.IndexOf("Name:", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        currentName = ExtractEcfHeaderName(line);
                        if (!string.IsNullOrEmpty(currentName))
                        {
                            int refIdx = line.IndexOf("Ref:", StringComparison.OrdinalIgnoreCase);
                            if (refIdx >= 0)
                            {
                                string refSub = line.Substring(refIdx + 4).Trim();
                                int endIdx = refSub.IndexOfAny([',', '}', '#', '\t', ' ']);
                                if (endIdx >= 0) refSub = refSub.Substring(0, endIdx);
                                string parentName = refSub.Trim().Trim('"', '\'');
                                if (!string.IsNullOrEmpty(parentName))
                                    itemParentRef[currentName] = parentName;
                            }
                        }
                    }
                    else if (line.IndexOf("Child", StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        currentName = null;
                    }
                    continue;
                }

                if (currentName != null && line.StartsWith("StackSize:", StringComparison.OrdinalIgnoreCase))
                {
                    string valStr = line.Substring("StackSize:".Length).Split('#')[0].Trim();
                    if (int.TryParse(valStr, out int stackSize) && stackSize > 0)
                        itemMaxStackSize[currentName] = stackSize;
                }
            }
        }
        private readonly Dictionary<string, string> itemParentRef = [with(StringComparer.OrdinalIgnoreCase)];

        private void ResolveInheritedStackSizes()
        {
            foreach (var kvp in itemParentRef)
            {
                if (itemMaxStackSize.ContainsKey(kvp.Key))
                    continue;

                string parent = kvp.Value;
                int guard = 0;
                while (!string.IsNullOrEmpty(parent) && guard++ < 10)
                {
                    if (itemMaxStackSize.TryGetValue(parent, out int inherited))
                    {
                        itemMaxStackSize[kvp.Key] = inherited;
                        break;
                    }
                    itemParentRef.TryGetValue(parent, out parent);
                }
            }
        }


        private bool TryAddBlockRecipeIngredients(int blockId, int multiplier, Dictionary<string, int> targetComponents)
        {
            if (multiplier <= 0 || !idToName.TryGetValue(blockId, out string blockName))
                return false;
            if (blockId == 3168 || blockId == 1402 ||
            salvageCoreBlockNames.Contains(blockName) ||
            blockName.IndexOf("Salvage", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            string templateName = blockToTemplate.TryGetValue(blockName, out string mapped) ? mapped : blockName;
            if (templateInputs.TryGetValue(templateName, out var inputs) && inputs.Count > 0)
            {
                foreach (var kvp in inputs)
                {
                    if (!targetComponents.ContainsKey(kvp.Key))
                        targetComponents[kvp.Key] = 0;
                    targetComponents[kvp.Key] += kvp.Value * multiplier;
                }
                return true;
            }
            if (blockToMaterial.TryGetValue(blockName, out string mat))
            {
                if (mat.IndexOf("combat", StringComparison.OrdinalIgnoreCase) >= 0 ||
                mat.IndexOf("titanium", StringComparison.OrdinalIgnoreCase) >= 0 ||
                mat.IndexOf("xeno", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    AddComponentRaw(targetComponents, "TitaniumPlate", 2 * multiplier);
                    AddComponentRaw(targetComponents, "SteelPlate", 2 * multiplier);
                    return true;
                }
                if (mat.IndexOf("hardened", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    AddComponentRaw(targetComponents, "TitaniumPlate", 1 * multiplier);
                    AddComponentRaw(targetComponents, "SteelPlate", 2 * multiplier);
                    return true;
                }
                if (mat.IndexOf("plastic", StringComparison.OrdinalIgnoreCase) >= 0 ||
                mat.IndexOf("carbon", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    AddComponentRaw(targetComponents, "Plastic", 2 * multiplier);
                    AddComponentRaw(targetComponents, "CarbonSubstrate", 2 * multiplier);
                    return true;
                }
                if (mat.IndexOf("wood", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    AddComponentRaw(targetComponents, "WoodPlanks", 2 * multiplier);
                    return true;
                }
                if (mat.IndexOf("glass", StringComparison.OrdinalIgnoreCase) >= 0 ||
                mat.IndexOf("window", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    AddComponentRaw(targetComponents, "SiliconIngot", 2 * multiplier);
                    AddComponentRaw(targetComponents, "SteelPlate", 1 * multiplier);
                    return true;
                }
            }
            return false;
        }
        // =====================================================================
        // PLAYFIELD LIFECYCLE & TICK LOOP
        // =====================================================================
        private void OnPlayfieldLoaded(IPlayfield playfield)
        {
            currentPlayfield = playfield;
            modApi.Log($"[SALVAGE-PF] Playfield loaded: {playfield.Name}");
            EnsureBlockMappingLoaded();
            EnsureBlockRecipesLoaded();           
        }
        private void OnPlayfieldUpdate()
        {
            UpdateActiveDroneSwarms();
            ProcessBridgeConsoles();
            if (pendingScans.Count > 0)
            {
                ulong now = modApi.Application.GameTicks;
                for (int i = pendingScans.Count - 1; i >= 0; i--)
                {
                    if (now >= pendingScans[i].Key)
                    {
                        IEntity target = pendingScans[i].Value;
                        pendingScans.RemoveAt(i);
                        InspectEntity(target);
                    }
                }
            }
            if (activeJob != null && modApi.Application.GameTicks >= activeJob.EndTick)
            {
                CompleteSalvage();
            }
        }
        private void OnPlayfieldPacketReceived(string channel, string playfieldName, byte[] data)
        {
            if (channel != NET_CHANNEL)
                return;
            try
            {
                using var ms = new MemoryStream(data);
                using var reader = new BinaryReader(ms);
                string command = reader.ReadString();
                int playerEntityId = reader.ReadInt32();
                int targetId = reader.ReadInt32();
                if (command == "DEPOSIT_SALVAGE")
                {
                    ProcessDepositRequest(playerEntityId, targetId);
                }
            }
            catch (Exception ex)
            {
                modApi.Log($"[SALVAGE-PF] NETWORK PACKET ERROR: {ex}");
            }
        }
        private void ProcessDepositRequest(int playerEntityId, int targetId)
        {
            if (currentPlayfield == null || !currentPlayfield.Entities.TryGetValue(targetId, out IEntity targetEntity))
                return;
            if (!TryFindPlayerSalvager(currentPlayfield, playerEntityId, out int salvagerShipId, out VectorInt3 salvagerPos))
                return;
            InspectEntity(targetEntity);
            SalvageRewardPackage rewards = BuildRewardPackage(lastEstimate);
            SalvageJob job = new()
            {
                PlayerEntityId = playerEntityId,
                SalvagerStructureId = salvagerShipId,
                SalvagerBlockPos = salvagerPos,
                TargetStructureId = targetEntity.Id,
                TargetStructureName = targetEntity.Name,
                StartTick = modApi.Application.GameTicks,
                EndTick = modApi.Application.GameTicks + 100,
                PendingRewards = rewards
            };
            if (!DepositRewardsToSalvager(currentPlayfield, job))
            {
                activeJob = job;
            }
        }
        private void CompleteSalvage()
        {
            if (activeJob == null)
                return;
            if (DepositRewardsToSalvager(currentPlayfield, activeJob))
                activeJob = null;
            else
                activeJob.EndTick = modApi.Application.GameTicks + 100;
        }
        private bool TryFindPlayerSalvager(IPlayfield pf, int playerEntityId, out int salvagerStructureId, out VectorInt3 salvagerPos)
        {
            salvagerStructureId = -1;
            salvagerPos = default;
            if (pf == null || !pf.Entities.TryGetValue(playerEntityId, out IEntity player))
                return false;
            foreach (var kvp in pf.Entities)
            {
                IEntity ent = kvp.Value;
                if (ent.Structure == null || ent.Id == playerEntityId)
                    continue;
                if (Vector3.Distance(player.Position, ent.Position) > 100f)
                    continue;
                if (TryFindSalvagerOnStructure(ent.Structure, out VectorInt3 pos))
                {
                    salvagerStructureId = ent.Id;
                    salvagerPos = pos;
                    return true;
                }
            }
            return false;
        }
        // =====================================================================
        // STRUCTURE SCAN & REWARD ESTIMATION
        // =====================================================================
        private void InspectEntity(IEntity entity)
        {
            InspectEntity(entity, tierConfigs[0]);
        }
        private void InspectEntity(IEntity entity, SalvageTierStats tier)
        {
            if (entity == null || entity.Structure == null)
                return;
            EnsureBlockMappingLoaded();
            EnsureBlockRecipesLoaded();
            SalvageTierStats activeTier = tier ?? tierConfigs[0];
            IStructure structure = entity.Structure;
            DeepSalvageEstimate estimate = new()
            {
                StructureName = entity.Name,
                Blocks = structure.BlockCount > 0 ? structure.BlockCount : 2233,
                AppliedTier = activeTier
            };
            if (structure.PentaxidTank != null) estimate.Pentaxid = structure.PentaxidTank.Content;
            if (structure.FuelTank != null) estimate.Fuel = structure.FuelTank.Content;
            if (structure.OxygenTank != null) estimate.Oxygen = structure.OxygenTank.Content;
            int discoveredDevices = 0;
            HashSet<VectorInt3> scannedPositions = [];
            HashSet<IContainer> scannedContainers = [];
            VectorInt3 sampleAnchor = default;
            bool hasAnchor = false;
            foreach (DeviceTypeName deviceType in Enum.GetValues(typeof(DeviceTypeName)))
            {
                IDevicePosList posList = structure.GetDevices(deviceType);
                if (posList == null || posList.Count == 0)
                    continue;
                for (int i = 0; i < posList.Count; i++)
                {
                    VectorInt3 pos = posList.GetAt(i);
                    if (!scannedPositions.Add(pos))
                        continue;
                    if (!hasAnchor)
                    {
                        sampleAnchor = pos;
                        hasAnchor = true;
                    }
                    discoveredDevices++;
                    IContainer container = structure.GetDevice<IContainer>(pos);
                    if (container != null && scannedContainers.Add(container))
                    {
                        List<ItemStack> items = container.GetContent();
                        if (items != null)
                        {
                            foreach (var stack in items)
                            {
                                string itemName = idToName.TryGetValue(stack.id, out string iName) ? iName : $"ItemID_{stack.id}";
                                if (!estimate.Loot.ContainsKey(itemName))
                                    estimate.Loot[itemName] = 0;
                                estimate.Loot[itemName] += stack.count;
                            }
                        }
                    }
                }
            }
            Dictionary<int, int> sampledBlockCounts = [];
            int totalSampledBlocks = 0;
            int totalDeviceBlocks = 0;
            if (hasAnchor)
            {
                for (int dx = -45; dx <= 45; dx++)
                {
                    for (int dy = -45; dy <= 45; dy++)
                    {
                        for (int dz = -45; dz <= 45; dz++)
                        {
                            VectorInt3 p = new(sampleAnchor.x + dx, sampleAnchor.y + dy, sampleAnchor.z + dz);
                            IBlock b = structure.GetBlock(p);
                            if (b == null)
                                continue;
                            b.Get(out int bId, out _, out _, out _);
                            if (bId <= 0 || bId == 3168 || bId == 1402 || bId == 558)
                                continue;
                            if (!sampledBlockCounts.ContainsKey(bId))
                                sampledBlockCounts[bId] = 0;
                            sampledBlockCounts[bId]++;
                            totalSampledBlocks++;
                            if (scannedPositions.Contains(p) ||
                            (blockToMaterial.TryGetValue(idToName.TryGetValue(bId, out string bn) ? bn : "", out string mat) &&
                            (mat == "metal" || mat == "metalhard" || mat == "metallight")))
                            {
                                totalDeviceBlocks++;
                            }
                        }
                    }
                }
            }
            if (totalSampledBlocks > 0)
            {
                double scaleFactor = (double)estimate.Blocks / totalSampledBlocks;
                if (Math.Abs(estimate.Blocks - totalSampledBlocks) <= 15)
                    scaleFactor = 1.0;
                int unmatchedBlocks = 0;
                foreach (var kvp in sampledBlockCounts)
                {
                    int bId = kvp.Key;
                    int finalCount = Math.Max(1, (int)Math.Round(kvp.Value * scaleFactor));
                    string bName = idToName.TryGetValue(bId, out string bn) ? bn : "";
                    string mat = blockToMaterial.TryGetValue(bName, out string m) ? m : "";
                    bool isDeviceBlock = !string.IsNullOrEmpty(bName) &&
                    (mat == "metal" || mat == "metalhard" || mat == "metallight") &&
                    IsRecoverableIntactDevice(bId, bName);
                    int intactWins = 0;
                    if (isDeviceBlock && activeTier.WholeDeviceChance > 0)
                    {
                        for (int r = 0; r < finalCount; r++)
                        {
                            if (salvageRng.NextDouble() < activeTier.WholeDeviceChance)
                                intactWins++;
                        }
                    }
                    if (intactWins > 0)
                    {
                        if (!estimate.Loot.ContainsKey(bName))
                            estimate.Loot[bName] = 0;
                        estimate.Loot[bName] += intactWins;
                        estimate.IntactDevicesRecovered += intactWins;
                    }
                    int remainingToBreakdown = finalCount - intactWins;
                    if (remainingToBreakdown > 0 && !TryAddBlockRecipeIngredients(bId, remainingToBreakdown, estimate.Components))
                        unmatchedBlocks += remainingToBreakdown;
                }
                if (unmatchedBlocks > 0)
                    AddComponentRaw(estimate.Components, "SteelPlate", unmatchedBlocks * SteelPlatesPerBlock);
                estimate.Devices = Math.Max(discoveredDevices, (int)Math.Round(totalDeviceBlocks * scaleFactor));
            }
            else
            {
                int nonCoreBlocks = Math.Max(0, estimate.Blocks - 1);
                estimate.Blocks = nonCoreBlocks;
                if (nonCoreBlocks > 0)
                    AddComponentRaw(estimate.Components, "SteelPlate", nonCoreBlocks * SteelPlatesPerBlock);
                estimate.Devices = discoveredDevices;
            }

            lastEstimate = estimate;
            modApi.Log($"[SALVAGE-PF] Scanned {estimate.StructureName} ({activeTier.TierName}): Blocks={estimate.Blocks}, Devices={estimate.Devices}, IntactDevices={estimate.IntactDevicesRecovered}, ComponentTypes={estimate.Components.Count}");
        }
        private bool IsRecoverableIntactDevice(int blockId, string blockName)
        {
            if (string.IsNullOrEmpty(blockName) || !nameToId.ContainsKey(blockName))
                return false;
            if (blockId == 3168 || blockId == 1402 || blockId == 558 ||
            blockId == 2772 || blockId == 2773 || blockId == 2774 || blockId == 2775 ||
            blockName.StartsWith("Hull", StringComparison.OrdinalIgnoreCase) ||
            blockName.StartsWith("Ramp", StringComparison.OrdinalIgnoreCase) ||
            blockName.IndexOf("Alien", StringComparison.OrdinalIgnoreCase) >= 0 ||
            blockName.IndexOf("Core", StringComparison.OrdinalIgnoreCase) >= 0)
                return false;
            return true;
        }
        private void AddComponentRaw(Dictionary<string, int> dict, string key, int amount)
        {
            if (amount <= 0)
                return;
            if (!dict.ContainsKey(key))
                dict[key] = 0;
            dict[key] += amount;
        }
        private SalvageRewardPackage BuildRewardPackage(DeepSalvageEstimate estimate)
        {
            float eff = estimate.AppliedTier != null ? estimate.AppliedTier.Efficiency : SalvageEfficiency;
            SalvageRewardPackage rewards = new()
            {
                Fuel = (int)((estimate.Fuel / Math.Max(1f, FuelUnitsPerCell)) * eff * FuelRecoveryMultiplier),
                Oxygen = (int)((estimate.Oxygen / Math.Max(1f, OxygenUnitsPerBottle)) * eff * OxygenRecoveryMultiplier),
                Pentaxid = (int)(estimate.Pentaxid * eff * PentaxidRecoveryMultiplier)
            };
            foreach (var comp in estimate.Components)
            {
                int recovered = (int)Math.Floor(comp.Value * eff);
                if (recovered > 0)
                {
                    if (!rewards.Loot.ContainsKey(comp.Key))
                        rewards.Loot[comp.Key] = 0;
                    rewards.Loot[comp.Key] += recovered;
                }
            }
            foreach (var item in estimate.Loot)
            {
                int recovered = Math.Max(MinimumRecoveredItemStacks, (int)Math.Floor(item.Value * eff));
                if (nameToId.TryGetValue(item.Key, out int itemId) && IsRecoverableIntactDevice(itemId, item.Key))
                    recovered = item.Value;
                if (!rewards.Loot.ContainsKey(item.Key))
                    rewards.Loot[item.Key] = 0;
                rewards.Loot[item.Key] += recovered;
            }
            if (RemoveWreckOnComplete && !string.IsNullOrEmpty(estimate.SalvageCoreBlockName))
            {
                if (!rewards.Loot.ContainsKey(estimate.SalvageCoreBlockName))
                    rewards.Loot[estimate.SalvageCoreBlockName] = 0;
                rewards.Loot[estimate.SalvageCoreBlockName] += 1;
            }
            return rewards;
        }
        // =====================================================================
        // CONTAINER DEPOSIT HELPERS
        // =====================================================================
        private bool DepositRewardsToSalvager(IPlayfield playfield, SalvageJob job)
        {
            if (playfield == null || job == null || job.PendingRewards == null)
                return false;
            if (!playfield.Entities.TryGetValue(job.SalvagerStructureId, out IEntity salvagerShip) || salvagerShip.Structure == null)
                return false;
            IContainer container = salvagerShip.Structure.GetDevice<IContainer>(job.SalvagerBlockPos);
            if (container == null)
                return false;
            Dictionary<int, int> itemsToDeposit = ConvertPackageToItemIds(job.PendingRewards);
            if (itemsToDeposit.Count == 0)
                return true;
            List<ItemStack> currentStacks = container.GetContent() ?? [];
            const int MAX_SLOTS = 128;
            bool anyOverflow = false;
            foreach (var kvp in new List<KeyValuePair<int, int>>(itemsToDeposit))
            {
                int itemId = kvp.Key;
                int remaining = kvp.Value;
                int maxStackSize = GetMaxStackSizeForItem(itemId);
                for (int i = 0; i < currentStacks.Count && remaining > 0; i++)
                {
                    if (currentStacks[i].id == itemId && currentStacks[i].count < maxStackSize)
                    {
                        int space = maxStackSize - currentStacks[i].count;
                        int add = Math.Min(space, remaining);
                        currentStacks[i] = new ItemStack(itemId, currentStacks[i].count + add) { slotIdx = currentStacks[i].slotIdx };
                        remaining -= add;
                    }
                }

                while (remaining > 0 && currentStacks.Count < MAX_SLOTS)
                {
                    int add = Math.Min(maxStackSize, remaining);
                    byte nextSlot = FindNextFreeSlot(currentStacks, MAX_SLOTS);
                    currentStacks.Add(new ItemStack(itemId, add) { slotIdx = nextSlot });
                    remaining -= add;
                }

                if (remaining > 0)
                {
                    anyOverflow = true;
                    UpdateRemainingPackage(job.PendingRewards, itemId, remaining);
                }
                else
                {
                    UpdateRemainingPackage(job.PendingRewards, itemId, 0);
                }
            }
            container.SetContent(currentStacks);
            return !anyOverflow;
        }
        private byte FindNextFreeSlot(List<ItemStack> stacks, int maxSlots)
        {
            HashSet<byte> used = [];
            foreach (var s in stacks)
                used.Add(s.slotIdx);
            for (byte i = 0; i < maxSlots; i++)
            {
                if (!used.Contains(i))
                    return i;
            }
            return 0;
        }
        private Dictionary<int, int> ConvertPackageToItemIds(SalvageRewardPackage pkg)
        {
            var result = new Dictionary<int, int>();
            void AddByConfigName(string configName, int count)
            {
                if (count > 0 && nameToId.TryGetValue(configName, out int id))
                {
                    if (!result.ContainsKey(id)) result[id] = 0;
                    result[id] += count;
                }
            }
            AddByConfigName("SteelPlate", pkg.SteelPlates);
            AddByConfigName("Motor", pkg.Motors);
            AddByConfigName("Electronics", pkg.Electronics);
            AddByConfigName("Computer", pkg.Computers);
            AddByConfigName("EnergyCell", pkg.Fuel);
            AddByConfigName("OxygenBottleLarge", pkg.Oxygen);
            AddByConfigName("PentaxidCrystal", pkg.Pentaxid);
            foreach (var loot in pkg.Loot)
                AddByConfigName(loot.Key, loot.Value);
            return result;
        }
        private void UpdateRemainingPackage(SalvageRewardPackage pkg, int itemId, int remaining)
        {
            if (!idToName.TryGetValue(itemId, out string name))
                return;
            if (name == "SteelPlate") pkg.SteelPlates = remaining;
            else if (name == "Motor") pkg.Motors = remaining;
            else if (name == "Electronics") pkg.Electronics = remaining;
            else if (name == "Computer") pkg.Computers = remaining;
            else if (name == "EnergyCell") pkg.Fuel = remaining;
            else if (name == "OxygenBottleLarge") pkg.Oxygen = remaining;
            else if (name == "PentaxidCrystal") pkg.Pentaxid = remaining;
            else if (pkg.Loot.ContainsKey(name))
            {
                if (remaining > 0) pkg.Loot[name] = remaining;
                else pkg.Loot.Remove(name);
            }
        }
        // =====================================================================
        // V2 BRIDGE CONSOLE & ANIMATED DRONE SWARM SYSTEM
        // =====================================================================
        private enum ConsolePhase
        {
            Idle,
            Scanned,
            Salvaging
        }
        private class ActiveSalvageDrone
        {
            public int EntityId;
            public VectorInt3 AssignedBlockPos;
            public bool HasBlockTarget;
            public bool ReturningToShip;
            public float HoverAngleOffset;
            public ulong NextZapTick;
        }
        private class ShipConsoleState
        {
            public int ShipEntityId;
            public ConsolePhase Phase = ConsolePhase.Idle;
            public int TargetEntityId = -1;
            public DeepSalvageEstimate CurrentEstimate;
            public SalvageTierStats ActiveTier;
            public ulong ScanExpireTick = 0;
            public SalvageJob ActiveJob;
            public string StatusBanner = "READY - FLIP 'SalvageControl' TO SCAN";
            public List<ActiveSalvageDrone> Drones = [];
            public Queue<VectorInt3> BlockQueue = new();
            public int TotalBlocksQueued = 0;
            public int BlocksHarvested = 0;
            public bool TankLootCollected = false;
            public bool SalvagerFullPaused = false;
            public ulong ReturnStartTick = 0;
        }
        private readonly Dictionary<int, ShipConsoleState> shipConsoles = [];
        private ulong nextConsoleTick = 0;
        private Queue<VectorInt3> BuildOutsideInBlockQueue(IStructure structure)
        {
            var result = new Queue<VectorInt3>();
            if (structure == null)
                return result;
            VectorInt3 anchor = default;
            bool hasAnchor = false;
            foreach (DeviceTypeName dt in Enum.GetValues(typeof(DeviceTypeName)))
            {
                IDevicePosList list = structure.GetDevices(dt);
                if (list != null && list.Count > 0)
                {
                    anchor = list.GetAt(0);
                    hasAnchor = true;
                    break;
                }
            }
            if (!hasAnchor)
                return result;
            var coords = new List<VectorInt3>();
            long sumX = 0, sumY = 0, sumZ = 0;
            for (int dx = -60; dx <= 60; dx++)
            {
                for (int dy = -60; dy <= 60; dy++)
                {
                    for (int dz = -60; dz <= 60; dz++)
                    {
                        VectorInt3 p = new(anchor.x + dx, anchor.y + dy, anchor.z + dz);
                        IBlock b = structure.GetBlock(p);
                        if (b == null) continue;
                        b.Get(out int bId, out _, out _, out _);
                        if (bId <= 0 || bId == 3168 || bId == 1402 || bId == 558)
                            continue;
                        coords.Add(p);
                        sumX += p.x;
                        sumY += p.y;
                        sumZ += p.z;
                    }
                }
            }
            if (coords.Count == 0)
                return result;
            float cx = (float)sumX / coords.Count;
            float cy = (float)sumY / coords.Count;
            float cz = (float)sumZ / coords.Count;
            coords.Sort((a, b) =>
            {
                float da = (a.x - cx) * (a.x - cx) + (a.y - cy) * (a.y - cy) + (a.z - cz) * (a.z - cz);
                float db = (b.x - cx) * (b.x - cx) + (b.y - cy) * (b.y - cy) + (b.z - cz) * (b.z - cz);
                return db.CompareTo(da);
            });
            foreach (var c in coords)
                result.Enqueue(c);
            return result;
        }
        private Vector3 GetDroneLaunchWorldPos(IEntity ship, VectorInt3 salvagerPos)
        {
            List<VectorInt3> bays = ship.Structure.GetDevicePositions("SalvageDroneBay");
            VectorInt3 originBlock = (bays != null && bays.Count > 0) ? bays[0] : salvagerPos;
            Vector3 worldOrigin = ship.Structure.StructToGlobalPos(originBlock);
            return worldOrigin + (ship.Rotation * Vector3.up * 8f);
        }
        private void SpawnSalvageDrones(IEntity ship, VectorInt3 salvagerPos, ShipConsoleState console, SalvageTierStats tier, ulong now)
        {
            DespawnConsoleDrones(console);
            int count = Math.Max(1, tier.DroneCount);
            Vector3 baseLaunch = GetDroneLaunchWorldPos(ship, salvagerPos);
            Vector3 right = ship.Rotation * Vector3.right;
            Vector3 forward = ship.Rotation * Vector3.forward;
            for (int i = 0; i < count; i++)
            {
                float angle = (float)(i * (2.0 * Math.PI / count));
                Vector3 offset = (right * (float)Math.Cos(angle) * 4f) + (forward * (float)Math.Sin(angle) * 4f);
                Vector3 spawnPos = baseLaunch + offset;
                try
                {
                    int droneId = currentPlayfield.SpawnEntity(DronePrefabName, spawnPos, ship.Rotation);
                    if (droneId > 0)
                    {
                        if (currentPlayfield.Entities.TryGetValue(droneId, out IEntity dEnt))
                            dEnt.MoveStop();
                        console.Drones.Add(new ActiveSalvageDrone
                        {
                            EntityId = droneId,
                            HasBlockTarget = false,
                            ReturningToShip = false,
                            HoverAngleOffset = angle,
                            NextZapTick = now + (ulong)(i * 3)
                        });
                    }
                }
                catch (Exception ex)
                {
                    modApi.Log($"[V2-DRONE] Failed to spawn drone #{i + 1} ('{DronePrefabName}'): {ex.Message}");
                }
            }
            modApi.Log($"[V2-DRONE] Launched {console.Drones.Count} '{DronePrefabName}' drone(s) from {ship.Name} ({tier.TierName}).");
        }
        private void DespawnConsoleDrones(ShipConsoleState console)
        {
            if (console == null || console.Drones.Count == 0)
                return;
            foreach (var d in console.Drones)
            {
                try
                {
                    if (currentPlayfield != null && currentPlayfield.Entities.ContainsKey(d.EntityId))
                        currentPlayfield.RemoveEntity(d.EntityId);
                }
                catch { }
            }
            console.Drones.Clear();
        }
        private bool HarvestSingleBlockToContainer(IEntity ship, VectorInt3 salvagerPos, IEntity targetEntity, VectorInt3 blockPos, SalvageTierStats tier, bool includeTanksAndLoot)
        {
            IStructure targetSt = targetEntity.Structure;
            IBlock block = targetSt.GetBlock(blockPos);
            if (block == null)
                return true;
            block.Get(out int blockId, out _, out _, out _);
            if (blockId <= 0 || blockId == 3168 || blockId == 1402 || blockId == 558)
                return true;
            string blockName = idToName.TryGetValue(blockId, out string bn) ? bn : "";
            string mat = blockToMaterial.TryGetValue(blockName, out string m) ? m : "";
            float eff = tier.Efficiency;
            var blockYield = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            bool isDeviceBlock = !string.IsNullOrEmpty(blockName) &&
            (mat == "metal" || mat == "metalhard" || mat == "metallight") &&
            IsRecoverableIntactDevice(blockId, blockName);
            if (isDeviceBlock && tier.WholeDeviceChance > 0 && salvageRng.NextDouble() < tier.WholeDeviceChance)
            {
                blockYield[blockName] = 1;
            }
            else
            {
                var rawComps = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                if (!TryAddBlockRecipeIngredients(blockId, 1, rawComps))
                    AddComponentRaw(rawComps, "SteelPlate", SteelPlatesPerBlock);
                foreach (var kvp in rawComps)
                {
                    float exact = kvp.Value * eff;
                    int whole = (int)Math.Floor(exact);
                    if (salvageRng.NextDouble() < (exact - whole))
                        whole++;
                    if (whole > 0)
                        blockYield[kvp.Key] = whole;
                }
            }
            IContainer wreckBox = targetSt.GetDevice<IContainer>(blockPos);
            if (wreckBox != null)
            {
                List<ItemStack> boxItems = wreckBox.GetContent();
                if (boxItems != null)
                {
                    foreach (var st in boxItems)
                    {
                        if (st.count <= 0) continue;
                        string iName = idToName.TryGetValue(st.id, out string nm) ? nm : "";
                        if (string.IsNullOrEmpty(iName)) continue;
                        int recovered = Math.Max(MinimumRecoveredItemStacks, (int)Math.Floor(st.count * eff));
                        if (!blockYield.ContainsKey(iName)) blockYield[iName] = 0;
                        blockYield[iName] += recovered;
                    }
                    wreckBox.SetContent([]);
                }
            }
            SalvageRewardPackage pkg = new();
            if (includeTanksAndLoot)
            {
                if (targetSt.FuelTank != null)
                    pkg.Fuel = (int)((targetSt.FuelTank.Content / Math.Max(1f, FuelUnitsPerCell)) * eff * FuelRecoveryMultiplier);
                if (targetSt.OxygenTank != null)
                    pkg.Oxygen = (int)((targetSt.OxygenTank.Content / Math.Max(1f, OxygenUnitsPerBottle)) * eff * OxygenRecoveryMultiplier);
                if (targetSt.PentaxidTank != null)
                    pkg.Pentaxid = (int)(targetSt.PentaxidTank.Content * eff * PentaxidRecoveryMultiplier);
            }
            pkg.Loot = blockYield;
            SalvageJob microJob = new()
            {
                SalvagerStructureId = ship.Id,
                SalvagerBlockPos = salvagerPos,
                PendingRewards = pkg
            };
            if (!DepositRewardsToSalvager(currentPlayfield, microJob))
                return false;
            block.Set(0);
            return true;
        }
        private bool zapEffectVerified = false;
        private bool zapEffectFailedLogged = false;
        private class ActiveZapEffect
        {
            public int EntityId;
            public Vector3 StartPos;
            public Vector3 EndPos;
            public ulong StartTick;
            public ulong ExpireTick;
        }
        private readonly List<ActiveZapEffect> activeZapEffects = [];

        private void SpawnSalvageZapEffect(Vector3 dronePos, Vector3 blockWorldPos, ulong now)
        {
            if (!EnableSalvageBeamEffects || currentPlayfield == null || string.IsNullOrEmpty(SalvageZapEffectName))
                return;

            Vector3 toBlock = blockWorldPos - dronePos;
            float dist = toBlock.magnitude;
            if (dist < 0.2f)
                return;

            Vector3 dir = toBlock / dist;
            Quaternion effectRot = Quaternion.LookRotation(dir);
            Vector3 startPos = dronePos + (dir * 1.2f);
            Vector3 endPos = blockWorldPos - (dir * 0.5f);

            try
            {
                int effectId = currentPlayfield.SpawnEntity(SalvageZapEffectName, startPos, effectRot);
                if (effectId > 0)
                {
                    if (currentPlayfield.Entities.TryGetValue(effectId, out IEntity fxEnt))
                        fxEnt.MoveStop();

                    if (!zapEffectVerified)
                    {
                        zapEffectVerified = true;
                        //modApi.Log($"[V2-FX] Zap effect '{SalvageZapEffectName}' spawned OK (ID={effectId}).");
                    }

                    activeZapEffects.Add(new ActiveZapEffect
                    {
                        EntityId = effectId,
                        StartPos = startPos,
                        EndPos = endPos,
                        StartTick = now,
                        ExpireTick = now + (ulong)Math.Max(2, SalvageEffectDurationTicks)
                    });
                }
                else if (!zapEffectFailedLogged)
                {
                    zapEffectFailedLogged = true;
                    //modApi.Log($"[V2-FX] SpawnEntity('{SalvageZapEffectName}') returned {effectId}.");
                }
            }
            catch (Exception)
            {
                if (!zapEffectFailedLogged)
                {
                    zapEffectFailedLogged = true;
                    //modApi.Log($"[V2-FX] Failed to spawn '{SalvageZapEffectName}': {ex.Message}");
                }
            }
        }

        private void CleanupExpiredZapEffects(ulong now)
        {
            if (activeZapEffects.Count == 0 || currentPlayfield == null)
                return;

            for (int i = activeZapEffects.Count - 1; i >= 0; i--)
            {
                ActiveZapEffect fx = activeZapEffects[i];
                if (now >= fx.ExpireTick)
                {
                    activeZapEffects.RemoveAt(i);
                    try
                    {
                        if (currentPlayfield.Entities.ContainsKey(fx.EntityId))
                            currentPlayfield.RemoveEntity(fx.EntityId);
                    }
                    catch { }
                }
                else if (currentPlayfield.Entities.TryGetValue(fx.EntityId, out IEntity fxEnt))
                {
                    fxEnt.MoveStop();
                    float total = Math.Max(1f, (float)(fx.ExpireTick - fx.StartTick));
                    float t = Math.Min(1f, (float)(now - fx.StartTick) / total);
                    fxEnt.Position = Vector3.Lerp(fx.StartPos, fx.EndPos, t);
                }
            }
        }


        private void UpdateActiveDroneSwarms()
        {
            if (currentPlayfield == null || shipConsoles.Count == 0)
                return;
            ulong now = modApi.Application.GameTicks;

            CleanupExpiredZapEffects(now);
            const float DT = 0.05f;
            foreach (var kvp in new List<KeyValuePair<int, ShipConsoleState>>(shipConsoles))
            {
                ShipConsoleState console = kvp.Value;
                if (console.Phase != ConsolePhase.Salvaging)
                    continue;
                if (!currentPlayfield.Entities.TryGetValue(console.ShipEntityId, out IEntity ship) || ship.Structure == null)
                {
                    ResetConsoleToIdle(console, "SHIP LOST - STANDBY");
                    continue;
                }
                if (!TryFindSalvagerOnStructure(ship.Structure, out VectorInt3 salvagerPos))
                {
                    ResetConsoleToIdle(console, "SALVAGE CONTAINER MISSING - ABORTED");
                    continue;
                }
                if (!currentPlayfield.Entities.TryGetValue(console.TargetEntityId, out IEntity targetEntity) || targetEntity.Structure == null)
                {
                    ResetConsoleToIdle(console, "TARGET LOST - FLIP LEVER TO SCAN");
                    continue;
                }
                SalvageTierStats tier = (console.CurrentEstimate != null && console.CurrentEstimate.AppliedTier != null)
                ? console.CurrentEstimate.AppliedTier
                : (console.ActiveTier ?? tierConfigs[0]);
                float effectiveSpeed = Math.Max(0.05f, tier.SpeedMultiplier * SalvageSpeedMultiplier);
                ulong zapCooldownTicks = (ulong)Math.Max(1, Math.Round(4.0 / effectiveSpeed));
                float effectiveFlySpeed = DroneFlySpeed * Math.Max(0.25f, SalvageSpeedMultiplier);
                //ulong zapCooldownTicks = (ulong)Math.Max(1, Math.Round(4.0 / Math.Max(0.25f, tier.SpeedMultiplier)));
                Vector3 bayWorldPos = GetDroneLaunchWorldPos(ship, salvagerPos);
                bool anyDroneStillWorking = false;
                bool allReturnedToBay = true;
                for (int i = console.Drones.Count - 1; i >= 0; i--)
                {
                    ActiveSalvageDrone drone = console.Drones[i];
                    if (!currentPlayfield.Entities.TryGetValue(drone.EntityId, out IEntity droneEnt))
                    {
                        if (drone.HasBlockTarget)
                            console.BlockQueue.Enqueue(drone.AssignedBlockPos);
                        console.Drones.RemoveAt(i);
                        continue;
                    }
                    droneEnt.MoveStop();
                    if (!drone.HasBlockTarget && !drone.ReturningToShip)
                    {
                        while (console.BlockQueue.Count > 0)
                        {
                            VectorInt3 nextPos = console.BlockQueue.Dequeue();
                            IBlock checkB = targetEntity.Structure.GetBlock(nextPos);
                            if (checkB != null)
                            {
                                checkB.Get(out int checkId, out _, out _, out _);
                                if (checkId > 0 && checkId != 3168 && checkId != 1402 && checkId != 558)
                                {
                                    drone.AssignedBlockPos = nextPos;
                                    drone.HasBlockTarget = true;
                                    break;
                                }
                            }
                            console.BlocksHarvested++;
                        }
                        if (!drone.HasBlockTarget)
                            drone.ReturningToShip = true;
                    }
                    if (drone.HasBlockTarget)
                    {
                        anyDroneStillWorking = true;
                        allReturnedToBay = false;
                        Vector3 blockWorld = targetEntity.Structure.StructToGlobalPos(drone.AssignedBlockPos);
                        Vector3 outward = blockWorld - targetEntity.Position;
                        if (outward.sqrMagnitude < 0.01f)
                            outward = new Vector3((float)Math.Cos(drone.HoverAngleOffset), 0.5f, (float)Math.Sin(drone.HoverAngleOffset));
                        outward.Normalize();
                        Vector3 hoverTarget = blockWorld + (outward * 4.5f);
                        Vector3 toHover = hoverTarget - droneEnt.Position;
                        float distToHover = toHover.magnitude;
                        if (distToHover > 0.25f)
                        {
                            float step = Math.Min(distToHover, effectiveFlySpeed * DT);
                            droneEnt.Position += (toHover.normalized * step);
                        }
                        Vector3 lookDir = blockWorld - droneEnt.Position;
                        if (lookDir.sqrMagnitude > 0.001f)
                            droneEnt.Rotation = Quaternion.LookRotation(lookDir.normalized);
                        if (distToHover <= 6.0f && now >= drone.NextZapTick)
                        {
                            bool includeTanks = !console.TankLootCollected;
                            bool harvested = HarvestSingleBlockToContainer(
                            ship,
                            salvagerPos,
                            targetEntity,
                            drone.AssignedBlockPos,
                            tier,
                            includeTanks
                            );
                            if (!harvested)
                            {
                                console.SalvagerFullPaused = true;
                                console.StatusBanner = "SALVAGER FULL! CLEAR SPACE TO CONTINUE";
                                drone.NextZapTick = now + 40;
                            }
                            else
                            {
                                console.SalvagerFullPaused = false;
                                console.StatusBanner = "DRONES DISMANTLING - FLIP TO CANCEL";
                                if (includeTanks)
                                    console.TankLootCollected = true;
                                console.BlocksHarvested++;
                                SpawnSalvageZapEffect(droneEnt.Position, blockWorld, now);
                                drone.HasBlockTarget = false;
                                drone.NextZapTick = now + zapCooldownTicks;
                            }
                        }
                    }
                    else if (drone.ReturningToShip)
                    {
                        Vector3 returnSlot = bayWorldPos + new Vector3((float)Math.Cos(drone.HoverAngleOffset) * 3f, 0f, (float)Math.Sin(drone.HoverAngleOffset) * 3f);
                        Vector3 toBay = returnSlot - droneEnt.Position;
                        float distToBay = toBay.magnitude;
                        if (distToBay > 6.5f)
                        {
                            allReturnedToBay = false;
                            float step = Math.Min(distToBay, effectiveFlySpeed * DT);
                            droneEnt.Position += (toBay.normalized * step);
                            if (toBay.sqrMagnitude > 0.001f)
                                droneEnt.Rotation = Quaternion.LookRotation(toBay.normalized);
                        }
                    }
                }
                if (!anyDroneStillWorking && console.BlockQueue.Count == 0)
                {
                    if (console.ReturnStartTick == 0)
                        console.ReturnStartTick = now;

                    if (allReturnedToBay || (now - console.ReturnStartTick) >= 80)
                    {
                        CompleteV2DroneSalvage(ship, salvagerPos, targetEntity, console);
                    }
                }
            }
        }
        private void CompleteV2DroneSalvage(IEntity ship, VectorInt3 salvagerPos, IEntity targetEntity, ShipConsoleState console)
        {
            string finishedName = targetEntity.Name;
            int finishedId = targetEntity.Id;
            if (RemoveWreckOnComplete && console.CurrentEstimate != null && !string.IsNullOrEmpty(console.CurrentEstimate.SalvageCoreBlockName))
            {
                var corePkg = new SalvageRewardPackage();
                corePkg.Loot[console.CurrentEstimate.SalvageCoreBlockName] = 1;
                var coreJob = new SalvageJob
                {
                    SalvagerStructureId = ship.Id,
                    SalvagerBlockPos = salvagerPos,
                    PendingRewards = corePkg
                };
                if (!DepositRewardsToSalvager(currentPlayfield, coreJob))
                {
                    console.SalvagerFullPaused = true;
                    console.StatusBanner = "SALVAGER FULL! FREE 1 SLOT FOR CORE";
                    return;
                }
            }
            DespawnConsoleDrones(console);
            if (RemoveWreckOnComplete && IsStructureOwnedByShipOrCrew(ship, targetEntity))
            {
                currentPlayfield.RemoveEntity(finishedId);
                modApi.Log($"[V2-DRONE] {ship.Name}: Completed block-by-block salvage & removed '{finishedName}' (ID={finishedId}).");
            }
            ResetConsoleToIdle(console, $"COMPLETE ({finishedName}) - FLIP TO SCAN");
        }
        private void ProcessBridgeConsoles()
        {
            if (currentPlayfield == null)
                return;
            ulong now = modApi.Application.GameTicks;
            if (now < nextConsoleTick)
                return;
            nextConsoleTick = now + 20;
            foreach (IEntity ship in new List<IEntity>(currentPlayfield.Entities.Values))
            {
                if (ship == null || ship.Structure == null)
                    continue;
                bool hasMonitor = HasSalvageMonitor(ship.Structure);
                bool hasContainer = TryFindSalvagerOnStructure(ship.Structure, out VectorInt3 salvagerPos);
                if (!hasMonitor && !hasContainer)
                    continue;
                if (!shipConsoles.TryGetValue(ship.Id, out ShipConsoleState console))
                {
                    console = new ShipConsoleState { ShipEntityId = ship.Id };
                    shipConsoles[ship.Id] = console;
                }
                console.ActiveTier = DetectShipSalvageTier(ship.Structure);
                if (console.ActiveTier.TierLevel == 0 && console.Phase == ConsolePhase.Scanned)
                {
                    ResetConsoleToIdle(console, "UNDER CONSTRUCTION - COMPLETE Mk1 SETUP");
                }
                if (console.Phase == ConsolePhase.Scanned && now >= console.ScanExpireTick)
                {
                    ResetConsoleToIdle(console, "SCAN TIMED OUT - FLIP LEVER TO SCAN");
                }
                if (console.ActiveTier.TierLevel >= 1)
                {
                    bool leverFlipped = CheckAndResetSwitch(ship.Structure, "SalvageControl");
                    if (leverFlipped)
                    {
                        switch (console.Phase)
                        {
                            case ConsolePhase.Idle:
                                HandleLeverScan(ship, console, now);
                                break;
                            case ConsolePhase.Scanned:
                                HandleLeverStart(ship, salvagerPos, console, now);
                                break;
                            case ConsolePhase.Salvaging:
                                ResetConsoleToIdle(console, "SALVAGE CANCELLED - FLIP LEVER TO SCAN");
                                modApi.Log($"[CONSOLE] {ship.Name}: Salvage cancelled by player (drones recalled).");
                                break;
                        }
                    }
                }
                string lcdText = BuildConsoleLcdText(ship, console, now);
                UpdateNamedLcds(ship.Structure, "SalvageMonitor", lcdText);
            }
        }
        private void ResetConsoleToIdle(ShipConsoleState console, string banner)
        {
            DespawnConsoleDrones(console);
            console.Phase = ConsolePhase.Idle;
            console.TargetEntityId = -1;
            console.CurrentEstimate = null;
            console.ScanExpireTick = 0;
            console.ActiveJob = null;
            console.BlockQueue.Clear();
            console.TotalBlocksQueued = 0;
            console.BlocksHarvested = 0;
            console.TankLootCollected = false;
            console.SalvagerFullPaused = false;
            console.StatusBanner = banner;
            console.ReturnStartTick = 0;
        }
        private readonly HashSet<string> salvageCoreBlockNames =
[
            with(StringComparer.OrdinalIgnoreCase),
"CoreSalvage",
"Eden_CoreSalvage",
"SalvageCore",
"CoreNoCPU"
];
        private bool IsStructureOwnedByShipOrCrew(IEntity ship, IEntity candidate)
        {
            if (candidate.Faction.Group == ship.Faction.Group && candidate.Faction.Id == ship.Faction.Id)
                return true;
            if (candidate.Faction.Group == FactionGroup.Player && currentPlayfield != null && currentPlayfield.Players != null)
            {
                if (currentPlayfield.Players.TryGetValue(candidate.Faction.Id, out IPlayer ownerPlayer))
                {
                    if (ship.Faction.Group == FactionGroup.Player && ship.Faction.Id == ownerPlayer.Id)
                        return true;
                    if (ship.Faction.Group == FactionGroup.Faction && ship.Faction.Id == ownerPlayer.Faction.Id)
                        return true;
                }
            }
            return false;
        }
        private bool HasValidSalvageCore(IStructure structure)
        {
            return HasValidSalvageCore(structure, out _);
        }
        private bool HasValidSalvageCore(IStructure structure, out string foundCoreBlockName)

        {
            foundCoreBlockName = "";
            if (structure == null)
                return false;
            if (structure.IsPowered)
                return false;
            HashSet<VectorInt3> checkedCoords = [];
            foreach (DeviceTypeName devType in Enum.GetValues(typeof(DeviceTypeName)))
            {
                IDevicePosList list = structure.GetDevices(devType);
                if (list == null || list.Count == 0)
                    continue;
                VectorInt3 anchor = list.GetAt(0);
                for (int dx = -30; dx <= 30; dx++)
                {
                    for (int dy = -30; dy <= 30; dy++)
                    {
                        for (int dz = -30; dz <= 30; dz++)
                        {
                            VectorInt3 p = new(anchor.x + dx, anchor.y + dy, anchor.z + dz);
                            if (!checkedCoords.Add(p))
                                continue;
                            IBlock block = structure.GetBlock(p);
                            if (block == null)
                                continue;
                            block.Get(out int blockId, out _, out _, out _);
                            if (blockId <= 0)
                                continue;
                            if (idToName.TryGetValue(blockId, out string blockName))
                            {
                                if (blockId == 3168 || blockId == 1402 ||
                                salvageCoreBlockNames.Contains(blockName) ||
                                blockName.Equals("Eden_CoreSalvage", StringComparison.OrdinalIgnoreCase) ||
                                blockName.Equals("CoreNoCPU", StringComparison.OrdinalIgnoreCase))
                                {
                                    foundCoreBlockName = blockName;
                                    return true;
                                }
                            }
                            else if (blockId == 3168)
                            {
                                foundCoreBlockName = "Eden_CoreSalvage";
                                return true;
                            }
                            else if (blockId == 1402)
                            {
                                foundCoreBlockName = "CoreNoCPU";
                                return true;
                            }
                            if (blockId == 558 || blockId == 2772 || blockId == 2773 || blockId == 2774 || blockId == 2775)
                                return false;
                        }
                    }
                }
                break;
            }
            return true;
        }
        private void HandleLeverScan(IEntity ship, ShipConsoleState console, ulong now)
        {
            SalvageTierStats tier = console.ActiveTier ?? tierConfigs[0];
            IEntity nearestTarget = null;
            string nearestCoreBlockName = "";
            float closestDist = tier.ScanRange;
            foreach (var kvp in currentPlayfield.Entities)
            {
                IEntity candidate = kvp.Value;
                if (candidate == null || candidate.Structure == null || candidate.Id == ship.Id)
                    continue;
                float dist = Vector3.Distance(ship.Position, candidate.Position);
                if (dist > closestDist)
                    continue;
                bool owned = IsStructureOwnedByShipOrCrew(ship, candidate);
                bool hasCore = HasValidSalvageCore(candidate.Structure, out string foundCoreName);
                if (!owned || !hasCore)
                    continue;
                if (TryFindSalvagerOnStructure(candidate.Structure, out _))
                    continue;
                closestDist = dist;
                nearestTarget = candidate;
                nearestCoreBlockName = foundCoreName;
            }
            if (nearestTarget == null)
            {
                ResetConsoleToIdle(console, $"NO SALVAGE-CORED WRECK WITHIN {tier.ScanRange:0}M");
                return;
            }
            InspectEntity(nearestTarget, tier);
            lastEstimate.SalvageCoreBlockName = nearestCoreBlockName;
            console.Phase = ConsolePhase.Scanned;
            console.TargetEntityId = nearestTarget.Id;
            console.CurrentEstimate = lastEstimate;
            console.ScanExpireTick = now + (ulong)(ScanTimeoutSeconds * 20);
            console.StatusBanner = $"TARGET LOCKED ({closestDist:0}m) - FLIP TO START";
            modApi.Log($"[CONSOLE] {ship.Name} ({tier.TierName}) locked '{nearestTarget.Name}' (ID={nearestTarget.Id}, Dist={closestDist:0}m).");
        }
        private void HandleLeverStart(IEntity ship, VectorInt3 salvagerPos, ShipConsoleState console, ulong now)
        {
            if (!currentPlayfield.Entities.TryGetValue(console.TargetEntityId, out IEntity targetEntity) ||
            targetEntity.Structure == null ||
            console.CurrentEstimate == null)
            {
                ResetConsoleToIdle(console, "TARGET LOST - FLIP LEVER TO SCAN");
                return;
            }
            if (!IsStructureOwnedByShipOrCrew(ship, targetEntity) ||
            !HasValidSalvageCore(targetEntity.Structure))
            {
                ResetConsoleToIdle(console, "SALVAGE CORE MISSING/UNOWNED - ABORTED");
                modApi.Log($"[CONSOLE] {ship.Name} aborted start: '{targetEntity.Name}' no longer has a valid owned Salvage Core.");
                return;
            }
            SalvageTierStats tier = console.CurrentEstimate.AppliedTier ?? console.ActiveTier ?? tierConfigs[0];
            Queue<VectorInt3> queue = BuildOutsideInBlockQueue(targetEntity.Structure);
            if (queue.Count == 0)
            {
                if (RemoveWreckOnComplete)
                {
                    CompleteV2DroneSalvage(ship, salvagerPos, targetEntity, console);
                }
                else
                {
                    ResetConsoleToIdle(console, "<color=#FF3333>⚠ WRECK STRIPPED - RETRIEVE SALVAGE CORE MANUALLY ⚠</color>");
                }
                return;
            }
            console.Phase = ConsolePhase.Salvaging;
            console.BlockQueue = queue;
            console.TotalBlocksQueued = queue.Count;
            console.BlocksHarvested = 0;
            console.TankLootCollected = false;
            console.SalvagerFullPaused = false;
            console.ReturnStartTick = 0;
            console.ActiveJob = new SalvageJob
            {
                PlayerEntityId = -1,
                SalvagerStructureId = ship.Id,
                SalvagerBlockPos = salvagerPos,
                TargetStructureId = targetEntity.Id,
                TargetStructureName = targetEntity.Name,
                StartTick = now,
                EndTick = now
            };
            console.StatusBanner = "DRONES DISMANTLING - FLIP TO CANCEL";
            SpawnSalvageDrones(ship, salvagerPos, console, tier, now);
            modApi.Log($"[CONSOLE] {ship.Name} ({tier.TierName}) deployed {console.Drones.Count} drones on '{targetEntity.Name}' ({queue.Count} blocks queued).");
        }
        private string BuildConsoleLcdText(IEntity ship, ShipConsoleState console, ulong now)
        {
            SalvageTierStats tier = console.ActiveTier ?? mk0ConstructionStats;
            var sb = new StringBuilder();
            // =================================================================
            // PRE-Mk1: SALVAGER UNDER CONSTRUCTION SCREEN
            // =================================================================
            if (tier.TierLevel == 0)
            {
                bool okContainer = TryFindSalvagerOnStructure(ship.Structure, out _);
                bool okControl = HasSalvageControl(ship.Structure);
                string tagMonitor = "<color=#00FF88>[OK]</color>";
                string tagContainer = okContainer ? "<color=#00FF88>[OK]</color>" : "<color=#FF5555>[MISSING]</color>";
                string tagControl = okControl ? "<color=#00FF88>[OK]</color>" : "<color=#FF5555>[MISSING]</color>";
                sb.AppendLine("<color=#FF8C00>=== SALVAGE CONSOLE [CONSTRUCTION] ===</color>");
                sb.AppendLine("STATUS: <color=#FFFF55>SALVAGER UNDER CONSTRUCTION</color>");
                sb.AppendLine("-----------------------------------");
                sb.AppendLine("Complete Mk1 base hardware to activate:");
                sb.AppendLine("");
                sb.AppendLine($" {tagMonitor} LCD Screen named: <color=#FFFFFF>SalvageMonitor</color>");
                sb.AppendLine($" {tagContainer} Cargo Box/Ctrl  : <color=#FFFFFF>SalvageContainer</color>");
                sb.AppendLine($" {tagControl} Lever/Switch    : <color=#FFFFFF>SalvageControl</color>");
                sb.AppendLine("");
                sb.AppendLine("<color=#AAAAAA>TIP: Open the lever in P-menu -> Signals");
                sb.AppendLine("and set its Tx Signal to 'SalvageControl'.");
                return sb.ToString();
            }
            sb.AppendLine($"<color=#FF8C00>=== SALVAGE CONSOLE [{tier.TierName}] ===</color>");
            sb.AppendLine($"EFF: <color=#00FFFF>{tier.Efficiency * 100:0}% | DRONES: {tier.DroneCount} | INTACT: {tier.WholeDeviceChance * 100:0}%");
            sb.AppendLine($"STATUS: <color=#00FF88>{console.StatusBanner}</color>");
            sb.AppendLine("-----------------------------------");
            if (console.Phase == ConsolePhase.Salvaging && console.ActiveJob != null)
            {
                int total = Math.Max(1, console.TotalBlocksQueued);
                int done = Math.Min(total, console.BlocksHarvested);
                float pct = Math.Min(100f, (float)done / total * 100f);
                int filled = (int)(pct / 5f);
                string bar = new string('█', filled) + new string('░', 20 - filled);
                sb.AppendLine($"TARGET: <color=#FFFFFF>{console.ActiveJob.TargetStructureName}</color>");
                sb.AppendLine($"PROGRESS: [{bar}] {pct:0}%");
                sb.AppendLine($"BLOCKS DISMANTLED: <color=#00FFFF>{done} / {total}</color>");
                sb.AppendLine($"ACTIVE DRONES: <color=#00FF88>{console.Drones.Count}x {DronePrefabName}</color>");
                sb.AppendLine("");
                sb.AppendLine("<color=#FF5555>[Flip 'SalvageControl' to CANCEL & RECALL]</color>");
                return sb.ToString();
            }
            if (console.Phase == ConsolePhase.Scanned && console.CurrentEstimate != null)
            {
                var est = console.CurrentEstimate;
                SalvageTierStats scanTier = est.AppliedTier ?? tier;
                float eff = scanTier.Efficiency;
                int timeoutSec = (int)Math.Max(0, (console.ScanExpireTick - now) / 20);
                int estFuelCells = (int)((est.Fuel / Math.Max(1f, FuelUnitsPerCell)) * eff * FuelRecoveryMultiplier);
                int estO2Bottles = (int)((est.Oxygen / Math.Max(1f, OxygenUnitsPerBottle)) * eff * OxygenRecoveryMultiplier);
                int estPentaxid = (int)(est.Pentaxid * eff * PentaxidRecoveryMultiplier);
                sb.AppendLine($"TARGET: <color=#FFFFFF>{est.StructureName}</color>");
                sb.AppendLine($"BLOCKS: {est.Blocks} | DEVICES: {est.Devices} | INTACT: {est.IntactDevicesRecovered}");
                sb.AppendLine($"DRONE SQUADRON: <color=#00FFFF>{scanTier.DroneCount}x {DronePrefabName}</color>");
                sb.AppendLine("-----------------------------------");
                var allLines = new List<string>();
                var sortedComps = new List<KeyValuePair<string, int>>(est.Components);
                sortedComps.Sort((a, b) => b.Value.CompareTo(a.Value));
                foreach (var kvp in sortedComps)
                {
                    int yieldQty = (int)Math.Floor(kvp.Value * eff);
                    if (yieldQty > 0)
                        allLines.Add($" • {kvp.Key,-18}: {yieldQty}");
                }
                if (estFuelCells > 0) allLines.Add($" • {"EnergyCell",-18}: {estFuelCells}");
                if (estO2Bottles > 0) allLines.Add($" • {"OxygenBottleLarge",-18}: {estO2Bottles}");
                if (estPentaxid > 0) allLines.Add($" • {"PentaxidCrystal",-18}: {estPentaxid}");
                foreach (var loot in est.Loot)
                {
                    int recovered = Math.Max(MinimumRecoveredItemStacks, (int)Math.Floor(loot.Value * eff));
                    if (nameToId.TryGetValue(loot.Key, out int lootId) && IsRecoverableIntactDevice(lootId, loot.Key))
                        recovered = loot.Value;
                    if (recovered > 0)
                        allLines.Add($" • {loot.Key,-18}: {recovered}");
                }
                if (RemoveWreckOnComplete && !string.IsNullOrEmpty(est.SalvageCoreBlockName))
                    allLines.Add(" • Salvage Core      : 1 (Returned)");
                const int WINDOW_SIZE = 7;
                if (allLines.Count <= WINDOW_SIZE)
                {
                    foreach (string line in allLines)
                        sb.AppendLine(line);
                }
                else
                {
                    int step = (int)((now / 40) % (ulong)((allLines.Count + 1) / 2));
                    int startIdx = (step * 2) % allLines.Count;
                    for (int i = 0; i < WINDOW_SIZE; i++)
                    {
                        int idx = (startIdx + i) % allLines.Count;
                        sb.AppendLine(allLines[idx]);
                    }
                    sb.AppendLine($"<color=#AAAAAA>   [Scrolling {allLines.Count} items...]</color>");
                }
                sb.AppendLine("");
                sb.AppendLine($"<color=#FFFF55>[Flip 'SalvageControl' to DEPLOY DRONES ({timeoutSec}s)]</color>");
                return sb.ToString();
            }
            // Idle phase
            sb.AppendLine("SYSTEM STANDBY");
            sb.AppendLine($"1. Fly within {tier.ScanRange:0}m of a salvage-cored wreck.");
            sb.AppendLine("2. Flip 'SalvageControl' lever to SCAN.");
            sb.AppendLine("3. Flip again within " + ScanTimeoutSeconds + "s to DEPLOY DRONES.");
            sb.AppendLine("4. Flip during salvage to CANCEL & RECALL.");
            sb.AppendLine("-----------------------------------");
            if (tier.TierLevel == 1)
            {
                bool okTurret = HasNamedMatchingDevice(ship.Structure, "SalvageTurret", mk2TurretPatterns);
                bool okCpu = HasNamedMatchingDevice(ship.Structure, "SalvageCpuMk2", mk2CpuPatterns);
                sb.AppendLine($"<color=#55FFFF>NEXT UPGRADE [Mk2] ({tierConfigs[1].Efficiency * 100:0}% Eff | {tierConfigs[1].DroneCount} Drones):</color>");
                sb.AppendLine($" • {(okTurret ? "<color=#00FF88>[OK]" : "<color=#FFAA00>[NEED]")} Multi-Turret named <color=#FFFFFF>SalvageTurret</color>");
                sb.AppendLine($" • {(okCpu ? "<color=#00FF88>[OK]" : "<color=#FFAA00>[NEED]")} Basic CPU named <color=#FFFFFF>SalvageCpuMk2</color>");
            }
            else if (tier.TierLevel == 2)
            {
                bool okRadar = HasNamedMatchingDevice(ship.Structure, "SalvageRadar", mk3RadarPatterns);
                bool okCpu = HasNamedMatchingDevice(ship.Structure, "SalvageCpuMk3", mk3CpuPatterns);
                sb.AppendLine($"<color=#55FFFF>NEXT UPGRADE [Mk3] ({tierConfigs[2].Efficiency * 100:0}% Eff | {tierConfigs[2].DroneCount} Drones):</color>");
                sb.AppendLine($" • {(okRadar ? "<color=#00FF88>[OK]" : "<color=#FFAA00>[NEED]")} CV Detector/Radar named <color=#FFFFFF>SalvageRadar</color>");
                sb.AppendLine($" • {(okCpu ? "<color=#00FF88>[OK]" : "<color=#FFAA00>[NEED]")} Improved CPU named <color=#FFFFFF>SalvageCpuMk3</color>");
            }
            else if (tier.TierLevel == 3)
            {
                bool okDrone = HasNamedMatchingDevice(ship.Structure, "SalvageDroneBay", mk4DronePatterns);
                bool okCpu = HasNamedMatchingDevice(ship.Structure, "SalvageCpuMk4", mk4CpuPatterns);
                sb.AppendLine($"<color=#55FFFF>NEXT UPGRADE [Mk4] ({tierConfigs[3].Efficiency * 100:0}% Eff | {tierConfigs[3].DroneCount} Drones):</color>");
                sb.AppendLine($" • {(okDrone ? "<color=#00FF88>[OK]" : "<color=#FFAA00>[NEED]")} Drone Bay/Pad named <color=#FFFFFF>SalvageDroneBay</color>");
                sb.AppendLine($" • {(okCpu ? "<color=#00FF88>[OK]" : "<color=#FFAA00>[NEED]")} Adv CPU/Aux named <color=#FFFFFF>SalvageCpuMk4</color>");
            }
            else
            {
                sb.AppendLine("<color=#00FF88>★ MAX UPGRADE REACHED [Mk4 CAPITAL RIG] ★</color>");
            }
            return sb.ToString();
        }
        private bool TryFindSalvagerOnStructure(IStructure structure, out VectorInt3 pos)
        {
            pos = default;
            if (structure == null)
                return false;
            List<VectorInt3> positions = structure.GetDevicePositions("SalvageContainer");
            if (positions == null || positions.Count == 0)
                return false;
            foreach (VectorInt3 p in positions)
            {
                IContainer container = structure.GetDevice<IContainer>(p);
                if (container != null)
                {
                    pos = p;
                    return true;
                }
            }
            return false;
        }
        private readonly Dictionary<string, bool> lastSignalStates = [];
        private bool CheckAndResetSwitch(IStructure structure, string controlName)
        {
            string signalToCheck = controlName;
            List<VectorInt3> positions = structure.GetDevicePositions(controlName);
            if (positions != null && positions.Count > 0)
            {
                string txName = structure.GetSendSignalName(positions[0]);
                if (!string.IsNullOrEmpty(txName))
                    signalToCheck = txName;
            }
            bool currentState = structure.GetSignalState(signalToCheck);
            string key = $"{structure.Id}:{signalToCheck}";
            if (!lastSignalStates.TryGetValue(key, out bool prevState))
            {
                lastSignalStates[key] = currentState;
                return false;
            }
            if (currentState != prevState)
            {
                lastSignalStates[key] = currentState;
                return true;
            }
            return false;
        }
        private void UpdateNamedLcds(IStructure structure, string lcdName, string text)
        {
            List<VectorInt3> positions = structure.GetDevicePositions(lcdName);
            if (positions == null || positions.Count == 0)
                return;
            foreach (VectorInt3 pos in positions)
            {
                ILcd lcd = structure.GetDevice<ILcd>(pos);
                lcd?.SetText(text);
            }
        }
    }
}