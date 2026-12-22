# Automated Salvage Drones (Empyrion - Galactic Survival)

An automated drone-swarm salvage mod for **Empyrion - Galactic Survival** (compatible with **Vanilla** and **Reforged Eden 2**). Build a dedicated salvage vessel, scan nearby cored wrecks from your bridge LCD console, and deploy a squadron of scraper drones to dismantle structures block-by-block into your cargo container.
Using stock items. Currently Reforged Eden2 tested only.
---

Description: Automated Salvager for Reforged Eden 2 - Dedicated Server
Author: Deathcondor
Version: 0.1
## Features

* **Live Bridge LCD Console:** Real-time status, wreck block/device breakdown, estimated component yields, scrolling loot manifest, and live dismantling progress bar.
* **Animated Drone Squadron:** Spawns physical scraper drones from your ship that fly out to the wreck, dismantle blocks outside-in, and return to bay upon completion.
* **Mk1 – Mk4 Hardware Progression:** Upgrade your salvage rig by installing and naming higher-tier ship devices to boost material efficiency, drone count, scan range, speed, and intact device recovery.
* **Dynamic Recipe & Loot Recovery:** Automatically parses active `BlocksConfig.ecf` and `Templates.ecf` (including scenario overrides like Reforged Eden 2) to recover authentic block ingredients, fuel, oxygen, pentaxid, container loot, and intact devices.
* **Safe Ownership & Core Verification:** Only targets unpowered, player/faction-owned wrecks fitted with a valid Salvage Core (`CoreSalvage`, `Eden_CoreSalvage`, `CoreNoCPU`), and returns the core when finished.

---

## Installation

### Dedicated Server / Local Co-op (Vanilla & Reforged Eden 2)
1. Download the latest `SalvageMod_v0.1.zip` from the **Releases** tab.
2. Extract the `SalvageMod` folder into your server's `Content\Mods\` directory:
   ```text
   Empyrion - Dedicated Server\Content\Mods\SalvageMod\
   ├── SalvageModDedi.dll
   ├── SalvageModDedi_Info.yaml
   └── SalvageConfig.yaml
   ```
3. Ensure the Mod API is enabled in your `dedicated.yaml` / `dedicated_EAH.yaml` and restart the server.

### Singleplayer / Scenario Install (untested)
Copy the `SalvageMod` folder into:
```text
Empyrion - Galactic Survival\Content\Mods\SalvageMod\
---

# =================================================================================================
# Note: Mod AUTOMATED SALVAGE - CONFIGURATION
# In-Game Setup
# ==============================================================================
# IN-GAME BRIDGE SETUP (Mk1 Basic System):
#   In the Control Panel (`P`) create a group called "AutoSalvager" or similar, then create below items and add them to this group.
#   (This will then allow you to rename the items):
#   1. Place any LCD Screen (1x2 recommended)     -> name it: SalvageMonitor
#   Note at this point if the LCD screen is powered you can see onscreen prompts, but below steps 2&3 will get you to a Mk1 Autosalvager.
#   2. Place any Cargo Box / Container Controller -> name it: SalvageContainer   
#   3. Place any Lever / Switch                   -> name it: SalvageControl
#      * IMPORTANT: In the P-menu Signals tab, set the lever's Tx signal to: SalvageControl, 
#        on the Signal Logic tab 2x AND and then click 'Add circuit' button.
#
#* Every flip automatically resets `SalvageControl` back to OFF and advances the state cleanly (`Scan` → `Start` → `Cancel`), while the `ScanTimeoutSeconds` (`60s`) countdown ticks down live right on the LCD!
#
# UPGRADE TIERS (Cumulative - each tier requires the previous tier's hardware):
#   Mk1 (Basic):       SalvageContainer + SalvageMonitor + SalvageControl
#   Mk2 (Industrial): + CV Turret-tool named 'SalvageTurret' + CPU Extender (Basic) named 'SalvageCpuMk2'
#   Mk3 (Heavy):      + CV Detector/Radar named 'SalvageRadar' + CPU Extender (Improved) named 'SalvageCpuMk3'
#   Mk4 (Capital):    + Drone Bay/Launchpad named 'SalvageDroneBay' + CPU Extender (Advanced) named 'SalvageCpuMk4'
# ==============================================================================

## How to Salvage a Wreck

1. **Core the Wreck:** Power down the target wreck and place a **Salvage Core** (`CoreSalvage`, `Eden_CoreSalvage`, or `CoreNoCPU`) on it so it belongs to you or your faction.
2. **Approach:** Fly your salvage vessel within scan range (`500m` at Mk1 up to `1000m` at Mk4).
3. **Scan:** Flip the **`SalvageControl`** lever once to lock onto the nearest valid wreck and preview estimated yields on **`SalvageMonitor`**.
4. **Deploy Drones:** Flip **`SalvageControl`** a second time within 60 seconds to launch your drone squadron.
5. **Cancel / Recall:** Flip **`SalvageControl`** at any time during salvage to immediately abort and recall all drones.

---

## Configuration (`SalvageConfig.yaml`)

Server admins can customize yields, drone behavior, and tier stats in `SalvageConfig.yaml`:

```yaml
Salvage:
  Efficiency: 0.50
  SalvageSpeedMultiplier: 4.0
  MinimumDurationSeconds: 10
  ScanTimeoutSeconds: 60
  RemoveWreckOnComplete: true
  DronePrefab: ScraperDrone_Blue
  DroneFlySpeed: 35.0
  SalvageCoreBlocks: CoreSalvage,Eden_CoreSalvage,SalvageCore,CoreNoCPU
  EnableSalvageBeamEffects: true
  SalvageZapEffectName: ScraperDrone_Blue
  SalvageEffectDurationTicks: 8


Resources:
  SteelPlatesPerBlock: 2
  MotorsPerDevice: 2
  ElectronicsPerDevice: 3
  ComputersPerDevice: 1
  FuelRecoveryMultiplier: 1.0
  OxygenRecoveryMultiplier: 1.0
  PentaxidRecoveryMultiplier: 1.0
  FuelUnitsPerCell: 50
  OxygenUnitsPerBottle: 250

Modules:
  Mk1:
    Efficiency: 0.50
    SpeedMultiplier: 1.00
    ScanRange: 500
    WholeDeviceChance: 0.05
    DroneCount: 1
  Mk2:
    Efficiency: 0.65
    SpeedMultiplier: 1.25
    ScanRange: 650
    WholeDeviceChance: 0.12
    DroneCount: 3
    TurretBlocks: TurretMSDrill,TurretMSTool,TurretMSMulti,TurretMSDeconstruct,Salvage,ToolTurret
    CpuBlocks: CPUExtenderSmall,CPUExtenderBasic,CPUExtenderT2,CPUExtenderCVT2,CPUExtenderBAT2,CPUExtender
  Mk3:
    Efficiency: 0.80
    SpeedMultiplier: 1.50
    ScanRange: 800
    WholeDeviceChance: 0.20
    DroneCount: 6
    RadarBlocks: DetectorCV,DetectorBA,Radar,Sensor
    CpuBlocks: CPUExtenderMedium,CPUExtenderImproved,CPUExtenderT3,CPUExtenderCVT3,CPUExtenderBAT3,CPUExtender
  Mk4:
    Efficiency: 1.00
    SpeedMultiplier: 2.00
    ScanRange: 1000
    WholeDeviceChance: 0.30
    DroneCount: 12
    DroneBayBlocks: DroneBay,DroneLaunchPad,Drone
    CpuBlocks: CPUExtenderLarge,CPUExtenderAdvanced,CPUExtenderT4,CPUExtenderCVT4,CPUExtenderBAT4,AuxCore,CPUExtender


Loot:
  RecoverContainerItems: true
  RecoverFridgeItems: true
  RecoverAmmo: true
  RecoverFood: true
  

 

