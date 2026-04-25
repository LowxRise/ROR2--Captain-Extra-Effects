using System;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using EntityStates.Captain.Weapon;
using RiskOfOptions;
using RiskOfOptions.Options;
using RiskOfOptions.OptionConfigs;
using RoR2;
using R2API;
using UnityEngine;

namespace CaptainExtraEffects
{
    [BepInDependency("com.rune580.riskofoptions", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    [BepInDependency(R2API.R2API.PluginGUID)]
    public sealed class CaptainExtraEffectsPlugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.fafnir62.CaptainExtraEffects";
        public const string PluginName = "Captain Extra Effects";
        public const string PluginVersion = "1.1.0";

        private const string ConfigSectionPowerTazer = "Power Tazer";
        private const string ConfigSectionBeaconsCooldown = "Beacons Cooldown";

        private const float DefaultBoostDuration = 3f;
        private const int DefaultExtraJumpCount = 1;
        private const float DefaultSpeedBoostPercent = 40f;

        private static ConfigEntry<float> tazerBoostDuration;
        private static ConfigEntry<bool> tazerEnableExtraJumps;
        private static ConfigEntry<int> tazerExtraJumpCount;
        private static ConfigEntry<bool> tazerEnableSpeedBoost;
        private static ConfigEntry<float> tazerSpeedBoostPercent;
        private static ConfigEntry<bool> tazerEnableAgile;

        private static BodyIndex captainBodyIndex = BodyIndex.None;

        private static BuffDef tazerBuff;

        // beacon cooldown related
        public static ConfigEntry<bool> EnableBeaconCD { get; set; }
        public static ConfigEntry<int> HealingBeaconCD { get; set; }
        public static ConfigEntry<int> ShockingBeaconCD { get; set; }
        public static ConfigEntry<int> EquipmentBeaconCD { get; set; }
        public static ConfigEntry<int> HackingBeaconCD { get; set; }

        private const int DefaultHealingBeaconCD =  60;
        private const int DefaultShockingBeaconCD =  60;
        private const int DefaultEquipmentBeaconCD =  90;
        private const int DefaultHackingBeaconCD =  240;

        public float[] beaconCooldowns;
        public string[] beaconNameTokens = new string[]
        {
            "CAPTAIN_SUPPLY_HEAL_NAME",
            "CAPTAIN_SUPPLY_SHOCKING_NAME",
            "CAPTAIN_SUPPLY_EQUIPMENT_RESTOCK_NAME",
            "CAPTAIN_SUPPLY_HACKING_NAME",
        };
        public float leftBeaconStopwatch = 0.0f;
        public float rightBeaconStopwatch = 0.0f;
        public float leftBeaconCooldown;
        public float rightBeaconCooldown;

        private void Awake()
        {
            BindConfig();
            RegisterRiskOfOptions();
            CreateBuff();

            On.EntityStates.Captain.Weapon.FireTazer.OnEnter += FireTazer_OnEnter;
            On.RoR2.CharacterBody.RecalculateStats += CharacterBody_RecalculateStats;
            On.RoR2.CharacterBody.Start += CharacterBody_Start;
            On.RoR2.CaptainSupplyDropController.FixedUpdate += OnRoR2SkillsCaptainSupplyDropSkillDefIsReady;

            Logger.LogInfo($"{PluginName} loaded.");

            // uncomment the following line to list all resources
            // foreach (var name in typeof(CaptainExtraEffectsPlugin).Assembly.GetManifestResourceNames())
            // {
            //     Logger.LogInfo($"RESOURCE: {name}");
            // }
        }

        private void OnDestroy()
        {
            On.EntityStates.Captain.Weapon.FireTazer.OnEnter -= FireTazer_OnEnter;
            On.RoR2.CharacterBody.RecalculateStats -= CharacterBody_RecalculateStats;
            On.RoR2.CharacterBody.Start -= CharacterBody_Start;
            On.RoR2.CaptainSupplyDropController.FixedUpdate -= OnRoR2SkillsCaptainSupplyDropSkillDefIsReady;
        }

        private static Sprite LoadEmbeddedSprite(string resourceName)
        {
            var assembly = typeof(CaptainExtraEffectsPlugin).Assembly;

            using (var stream = assembly.GetManifestResourceStream(resourceName))
            {
                if (stream == null)
                {
                    Debug.LogError($"Failed to load resource: {resourceName}");
                    return null;
                }

                byte[] buffer = new byte[stream.Length];
                stream.Read(buffer, 0, buffer.Length);

                Texture2D tex = new Texture2D(2, 2);
                tex.LoadImage(buffer);

                return Sprite.Create(
                    tex,
                    new Rect(0, 0, tex.width, tex.height),
                    new Vector2(0.5f, 0.5f)
                );
            }
        }

        private void CreateBuff()
        {
            tazerBuff = ScriptableObject.CreateInstance<BuffDef>();
            tazerBuff.name = "CaptainTazerBuff";
            tazerBuff.isDebuff = false;
            tazerBuff.canStack = false;
            tazerBuff.isCooldown = false;
            tazerBuff.iconSprite = LoadEmbeddedSprite("ExamplePlugin.Assets.tazer_buff_icon.png");

            ContentAddition.AddBuffDef(tazerBuff);
        }

        private void BindConfig()
        {
            tazerBoostDuration = Config.Bind(
                ConfigSectionPowerTazer,
                "Secondary Effects Duration",
                DefaultBoostDuration,
                new ConfigDescription(
                    "How long Power Tazer grants Captain an extra jump and the configured move speed bonus (in seconds). Default: " + DefaultBoostDuration,
                    new AcceptableValueRange<float>(0f, 30f)));

            tazerEnableExtraJumps = Config.Bind(
                ConfigSectionPowerTazer,
                "Enable Extra Jumps",
                true,
                "If enabled, Power Tazer grants extra jumps during the boost duration. Default: True");

            tazerExtraJumpCount = Config.Bind(
                ConfigSectionPowerTazer,
                "Extra Jump Count",
                DefaultExtraJumpCount,
                new ConfigDescription(
                    "How many extra jumps Power Tazer grants during the boost duration. Default: " + DefaultExtraJumpCount,
                    new AcceptableValueRange<int>(0, 20)));

            tazerEnableSpeedBoost = Config.Bind(
                ConfigSectionPowerTazer,
                "Enable Speed Boost",
                true,
                "If enabled, Power Tazer grants the configured move speed bonus during the boost duration. Default: True");

            tazerSpeedBoostPercent = Config.Bind(
                ConfigSectionPowerTazer,
                "Speed Boost Percent",
                DefaultSpeedBoostPercent,
                new ConfigDescription(
                    "Percent move speed bonus while the Power Tazer boost is active. For example 30 will grant +30% speed boost. Default: " + DefaultSpeedBoostPercent,
                    new AcceptableValueRange<float>(0f, 300f)));

            tazerEnableAgile = Config.Bind(
                ConfigSectionPowerTazer,
                "Enable Agile Tazer Boost",
                true,
                "If enabled, Tazer can be used while sprinting. Default: True");

            // beacon cooldown related
            EnableBeaconCD  = Config.Bind(
                ConfigSectionBeaconsCooldown,
                "Enable Beacons Cooldown",
                true,
                "If enabled, Beacons will recharge after certain amount of time. Default: True");

            HealingBeaconCD  = Config.Bind(
                ConfigSectionBeaconsCooldown,
                "Healing Beacon Cooldown",
                DefaultHealingBeaconCD,
                new ConfigDescription(
                    "Captain's Healing Beacon Cooldown in seconds. Default: " + DefaultHealingBeaconCD,
                    new AcceptableValueRange<int>(0, 720)));

            ShockingBeaconCD  = Config.Bind(
                ConfigSectionBeaconsCooldown,
                "Shocking Beacon Cooldown",
                DefaultShockingBeaconCD,
                new ConfigDescription(
                    "Captain's Shocking Beacon Cooldown in seconds. Default: " + DefaultShockingBeaconCD,
                    new AcceptableValueRange<int>(0, 720)));

            EquipmentBeaconCD  = Config.Bind(
                ConfigSectionBeaconsCooldown,
                "Equipment Beacon Cooldown",
                DefaultEquipmentBeaconCD,
                new ConfigDescription(
                    "Captain's Equipment Beacon Cooldown in seconds. Default: " + DefaultEquipmentBeaconCD,
                    new AcceptableValueRange<int>(0, 720)));

            HackingBeaconCD  = Config.Bind(
                ConfigSectionBeaconsCooldown,
                "Hacking Beacon Cooldown",
                DefaultHackingBeaconCD,
                new ConfigDescription(
                    "Captain's Hacking Beacon Cooldown in seconds. Default: " + DefaultHackingBeaconCD,
                    new AcceptableValueRange<int>(0, 720)));

            this.beaconCooldowns = new float[]
            {
                HealingBeaconCD.Value,
                ShockingBeaconCD.Value,
                EquipmentBeaconCD.Value,
                HackingBeaconCD.Value,
            };
        }

        private static void RegisterRiskOfOptions()
        {
            if (!Chainloader.PluginInfos.ContainsKey("com.rune580.riskofoptions"))
            {
                return;
            }

            ModSettingsManager.SetModDescription("Adds configurable Power Tazer mobility effects for Captain.");
            ModSettingsManager.AddOption(new StepSliderOption(tazerBoostDuration));
            ModSettingsManager.AddOption(new CheckBoxOption(tazerEnableExtraJumps));
            ModSettingsManager.AddOption(new IntSliderOption(tazerExtraJumpCount, new IntSliderConfig {min = 1, max = 20}));
            ModSettingsManager.AddOption(new CheckBoxOption(tazerEnableSpeedBoost));
            ModSettingsManager.AddOption(new StepSliderOption(tazerSpeedBoostPercent,  new StepSliderConfig {min = 0f,max = 300f, increment = 1f}));
            ModSettingsManager.AddOption(new CheckBoxOption(tazerEnableAgile));
            // beacon cooldown related
            ModSettingsManager.AddOption(new CheckBoxOption(EnableBeaconCD));
            ModSettingsManager.AddOption(new IntSliderOption(HealingBeaconCD, new IntSliderConfig {min = 1, max = 720}));
            ModSettingsManager.AddOption(new IntSliderOption(ShockingBeaconCD, new IntSliderConfig {min = 1, max = 720}));
            ModSettingsManager.AddOption(new IntSliderOption(EquipmentBeaconCD, new IntSliderConfig {min = 1, max = 720}));
            ModSettingsManager.AddOption(new IntSliderOption(HackingBeaconCD, new IntSliderConfig {min = 1, max = 720}));
        }

        private static void FireTazer_OnEnter(On.EntityStates.Captain.Weapon.FireTazer.orig_OnEnter orig, FireTazer self)
        {
            orig(self);

            CharacterBody body = self?.characterBody;
            if (!IsCaptain(body))
            {
                return;
            }

            CaptainTazerTracker tracker = body.GetComponent<CaptainTazerTracker>();
            if (tracker == null)
            {
                tracker = body.gameObject.AddComponent<CaptainTazerTracker>();
            }

            tracker.Activate(Mathf.Max(0f, tazerBoostDuration.Value));
            if(tazerEnableExtraJumps.Value || tazerEnableSpeedBoost.Value)
            {
                body.AddTimedBuff(tazerBuff, Mathf.Max(0f, tazerBoostDuration.Value));
            }
        }

        private static void CharacterBody_RecalculateStats(On.RoR2.CharacterBody.orig_RecalculateStats orig, CharacterBody self)
        {
            CaptainTazerTracker tracker = self ? self.GetComponent<CaptainTazerTracker>() : null;
            bool hasActiveTazerBoost = tracker != null && tracker.IsBoostActive;
            int extraJumpCount = tazerEnableExtraJumps.Value ? Math.Max(0, tazerExtraJumpCount.Value) : 0;

            if (hasActiveTazerBoost && extraJumpCount > 0)
            {
                self.baseJumpCount += extraJumpCount;
            }

            orig(self);

            if (hasActiveTazerBoost)
            {
                if (extraJumpCount > 0)
                {
                    self.baseJumpCount -= extraJumpCount;
                }

                if (tazerEnableSpeedBoost.Value)
                {
                    float moveSpeedMultiplier = 1f + Mathf.Max(0f, tazerSpeedBoostPercent.Value) / 100f;
                    self.moveSpeed *= moveSpeedMultiplier;
                    self.acceleration = self.baseMoveSpeed <= 0f
                        ? 0f
                        : self.moveSpeed / self.baseMoveSpeed * self.baseAcceleration;
                }
            }
        }

        private static void CharacterBody_Start(On.RoR2.CharacterBody.orig_Start orig, CharacterBody self)
        {
            orig(self);

            if (!IsCaptain(self))
                return;

            var skillLocator = self.skillLocator;
            if (!skillLocator || skillLocator.secondary == null)
            {
                return;
            }

            var family = skillLocator.secondary.skillFamily;
            if (family == null)
            {
                return;
            }

            foreach (var variant in family.variants)
            {
                var skillDef = variant.skillDef;
                if (skillDef == null)
                {
                    continue;
                }

                skillDef.cancelSprintingOnActivation = !tazerEnableAgile.Value;
            }
        }

        private static bool IsCaptain(CharacterBody body)
        {
            if (body == null)
            {
                return false;
            }

            if (captainBodyIndex == BodyIndex.None)
            {
                captainBodyIndex = BodyCatalog.FindBodyIndex("CaptainBody");
            }

            return captainBodyIndex != BodyIndex.None && body.bodyIndex == captainBodyIndex;
        }

        private sealed class CaptainTazerTracker : MonoBehaviour
        {
            private CharacterBody body;
            private float boostStopwatch;
            private bool wasBoostActive;

            public bool IsBoostActive => boostStopwatch > 0f;

            private void Awake()
            {
                body = GetComponent<CharacterBody>();
            }

            public void Activate(float duration)
            {
                if (body == null)
                {
                    body = GetComponent<CharacterBody>();
                }

                if (body != null && body.characterMotor != null)
                {
                    Vector3 velocity = body.characterMotor.velocity;
                    // Vertical boost to cancel fall damage
                    velocity.y = Mathf.Max(velocity.y, 6f);
                    body.characterMotor.velocity = velocity;
                }

                boostStopwatch = Mathf.Max(boostStopwatch, duration);
                UpdateStatsIfNeeded();
            }

            private void FixedUpdate()
            {
                if (boostStopwatch <= 0f)
                {
                    if (wasBoostActive)
                    {
                        UpdateStatsIfNeeded();
                    }

                    return;
                }

                boostStopwatch = Mathf.Max(0f, boostStopwatch - Time.fixedDeltaTime);
                UpdateStatsIfNeeded();
            }

            private void UpdateStatsIfNeeded()
            {
                bool isBoostActive = IsBoostActive;
                if (isBoostActive == wasBoostActive)
                {
                    return;
                }

                wasBoostActive = isBoostActive;

                if (body != null)
                {
                    body.MarkAllStatsDirty();
                    body.RecalculateStats();
                }
            }
        }

        private void OnRoR2SkillsCaptainSupplyDropSkillDefIsReady(
            On.RoR2.CaptainSupplyDropController.orig_FixedUpdate orig,
            RoR2.CaptainSupplyDropController self)
        {
            if(EnableBeaconCD.Value)
            {
                // In order for the checks to work, make sure these values are set properly
                self.supplyDrop1Skill.maxStock = 1 + self.supplyDrop1Skill.bonusStockFromBody;
                // Setting maxstock for right beacon seems to cause issues with when adding a beacon
                // Default skilldefs causing issues with the skill and internal stopwatch likely
                self.supplyDrop2Skill.maxStock = 1 + self.supplyDrop2Skill.bonusStockFromBody;

                // assign the left beacon and right beacon cooldowns for easy later use
                for (int i = 0; i < beaconNameTokens.Length; i++)
                {
                    if (self.supplyDrop1Skill.skillNameToken == beaconNameTokens[i])
                    {
                        leftBeaconCooldown = beaconCooldowns[i];
                    }
                    if (self.supplyDrop2Skill.skillNameToken == beaconNameTokens[i])
                    {
                        rightBeaconCooldown = beaconCooldowns[i];
                    }
                }

                // increment left beacon's stopwatch if we are not at max stocks
                if (self.supplyDrop1Skill.stock < self.supplyDrop1Skill.maxStock)
                {
                    leftBeaconStopwatch += Time.fixedDeltaTime; // increment stopwatch for beacon cooldowns
                }
                // increment right beacon's stopwatch if we are not at max stocks
                // if (self.supplyDrop2Skill.stock < self.supplyDrop2Skill.maxStock)
                const int MAX_SUPPLYDROP2_STOCK = 1; // Right beacon never exceeds 1, hard code it
                if (self.supplyDrop2Skill.stock < MAX_SUPPLYDROP2_STOCK)
                {
                    rightBeaconStopwatch += Time.fixedDeltaTime; // increment stopwatch for beacon cooldowns
                }

                // Prevent backup magazines from adding too many stocks of right beacon
                // Since rightbeacon will never have more than 1 stock, hard code it to have 1 unless it's 0
                if (self.supplyDrop2Skill.stock > 1)
                {
                    self.supplyDrop2Skill.stock = 1;
                }

                // Check left beacon and add stocks if needed
                if (leftBeaconStopwatch >= leftBeaconCooldown)
                {
                    leftBeaconStopwatch = 0.0f; // reset stopwatch for later
                    // Because AddOneStick() also resets internal stopwatch, just hard code it and fix it later for v2.0 rewrite
                    // self.supplyDrop1Skill.AddOneStock();
                    self.supplyDrop1Skill.stock += 1;
                }
                // Check right beacon and add stocks if needed
                if (rightBeaconStopwatch >= rightBeaconCooldown)
                {
                    rightBeaconStopwatch = 0.0f; // reset stopwatch for later
                    // Because AddOneStick() also resets internal stopwatch, just hard code it and fix it later for v2.0 rewrite
                    // self.supplyDrop2Skill.AddOneStock();
                    self.supplyDrop2Skill.stock += 1;
                }
            }

            orig(self); // Run original code
        }
    }
}
