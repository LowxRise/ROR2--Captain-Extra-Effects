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
    public sealed class ConfigValue<T>
    {
        public ConfigEntry<T> Entry;
        public readonly T DefaultValue;
        public readonly T MinValue;
        public readonly T MaxValue;

        public T Value => Entry.Value;

        public ConfigValue(T defaultValue)
        {
            DefaultValue = defaultValue;
            MinValue = default(T);
            MaxValue = default(T);
        }

        public ConfigValue(T defaultValue, T minValue, T maxValue)
        {
            DefaultValue = defaultValue;
            MinValue = minValue;
            MaxValue = maxValue;
        }

        public string DefaultAsString()
        {
            return $"Default: {DefaultValue}";
        }
    }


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

        private static ConfigValue<float> tazerBoostDuration = new ConfigValue<float>(3f, 1f, 6f);
        private static ConfigValue<bool> tazerEnableExtraJumps = new ConfigValue<bool>(true);
        private static ConfigValue<int> tazerExtraJumpCount = new ConfigValue<int>(1, 1, 5);
        private static ConfigValue<bool> tazerEnableSpeedBoost = new ConfigValue<bool>(true);
        private static ConfigValue<float> tazerSpeedBoostPercent = new ConfigValue<float>(40f, 0f, 100f);
        private static ConfigValue<bool> tazerEnableAgile = new ConfigValue<bool>(true);
        

        private static BodyIndex captainBodyIndex = BodyIndex.None;
        private static BuffDef tazerBuff;

        // beacon cooldown related

        private static ConfigValue<bool> EnableBeaconCD = new ConfigValue<bool>(true);
        private static ConfigValue<int> HealingBeaconCD = new ConfigValue<int>(60, 30, 720);
        private static ConfigValue<int> ShockingBeaconCD = new ConfigValue<int>(60, 30, 720);
        private static ConfigValue<int> EquipmentBeaconCD = new ConfigValue<int>(90, 45, 720);
        private static ConfigValue<int> HackingBeaconCD = new ConfigValue<int>(240, 120, 720);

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
            tazerBoostDuration.Entry = Config.Bind(
                ConfigSectionPowerTazer,
                "Secondary Effects Duration",
                tazerBoostDuration.DefaultValue,
                new ConfigDescription(
                    "How long Power Tazer grants Captain an extra jump and the configured move speed bonus (in seconds). " + tazerBoostDuration.DefaultAsString(),
                    new AcceptableValueRange<float>(tazerBoostDuration.MinValue, tazerBoostDuration.MaxValue)));

            tazerEnableExtraJumps.Entry = Config.Bind(
                ConfigSectionPowerTazer,
                "Enable Extra Jumps",
                tazerEnableExtraJumps.DefaultValue,
                "If enabled, Power Tazer grants extra jumps during the boost duration" + tazerEnableExtraJumps.DefaultAsString());

            tazerExtraJumpCount.Entry = Config.Bind(
                ConfigSectionPowerTazer,
                "Extra Jump Count",
                tazerExtraJumpCount.DefaultValue,
                new ConfigDescription(
                    "How many extra jumps Power Tazer grants during the boost duration. " + tazerExtraJumpCount.DefaultAsString(),
                    new AcceptableValueRange<int>(tazerExtraJumpCount.MinValue, tazerExtraJumpCount.MaxValue)));

            tazerEnableSpeedBoost.Entry = Config.Bind(
                ConfigSectionPowerTazer,
                "Enable Speed Boost",
                tazerEnableSpeedBoost.DefaultValue,
                "If enabled, Power Tazer grants the configured move speed bonus during the boost duration. " + tazerEnableSpeedBoost.DefaultAsString());

            tazerSpeedBoostPercent.Entry = Config.Bind(
                ConfigSectionPowerTazer,
                "Speed Boost Percent",
                tazerSpeedBoostPercent.DefaultValue,
                new ConfigDescription(
                    "Percent move speed bonus while the Power Tazer boost is active. For example 30 will grant +30% speed boost. " + tazerSpeedBoostPercent.DefaultAsString(),
                    new AcceptableValueRange<float>(0f, 300f)));

            tazerEnableAgile.Entry = Config.Bind(
                ConfigSectionPowerTazer,
                "Enable Agile Tazer Boost",
                tazerEnableAgile.DefaultValue,
                "If enabled, Tazer can be used while sprinting. " + tazerEnableAgile.DefaultAsString());

            // beacon cooldown related
            EnableBeaconCD.Entry = Config.Bind(
                ConfigSectionBeaconsCooldown,
                "Enable Beacons Cooldown",
                tazerEnableAgile.DefaultValue,
                "If enabled, Beacons will recharge after certain amount of time. " + tazerEnableAgile.DefaultAsString());

            HealingBeaconCD.Entry  = Config.Bind(
                ConfigSectionBeaconsCooldown,
                "Healing Beacon Cooldown",
                HealingBeaconCD.DefaultValue,
                new ConfigDescription(
                    "Captain's Healing Beacon Cooldown in seconds. " + HealingBeaconCD.DefaultAsString(),
                    new AcceptableValueRange<int>(HealingBeaconCD.MinValue, HealingBeaconCD.MaxValue)));

            ShockingBeaconCD.Entry  = Config.Bind(
                ConfigSectionBeaconsCooldown,
                "Shocking Beacon Cooldown",
                ShockingBeaconCD.DefaultValue,
                new ConfigDescription(
                    "Captain's Shocking Beacon Cooldown in seconds. " + ShockingBeaconCD.DefaultAsString(),
                    new AcceptableValueRange<int>(ShockingBeaconCD.MinValue, ShockingBeaconCD.MaxValue)));

            EquipmentBeaconCD.Entry = Config.Bind(
                ConfigSectionBeaconsCooldown,
                "Equipment Beacon Cooldown",
                EquipmentBeaconCD.DefaultValue,
                new ConfigDescription(
                    "Captain's Equipment Beacon Cooldown in seconds. Default: " + EquipmentBeaconCD.DefaultAsString(),
                    new AcceptableValueRange<int>(EquipmentBeaconCD.MinValue, EquipmentBeaconCD.MaxValue)));

            HackingBeaconCD.Entry  = Config.Bind(
                ConfigSectionBeaconsCooldown,
                "Hacking Beacon Cooldown",
                HackingBeaconCD.DefaultValue,
                new ConfigDescription(
                    "Captain's Hacking Beacon Cooldown in seconds. " + HackingBeaconCD.DefaultAsString(),
                    new AcceptableValueRange<int>(HackingBeaconCD.MinValue, HackingBeaconCD.MaxValue)));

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

            ModSettingsManager.SetModDescription("Adds configurable Power Tazer extra effects for Captain, and beacons restock cooldown.");
            Sprite icon = LoadEmbeddedSprite("ExamplePlugin.Assets.captain-extra-effects-icon-256.png");
            ModSettingsManager.SetModIcon(icon);
            ModSettingsManager.AddOption(new StepSliderOption(tazerBoostDuration.Entry, new StepSliderConfig { min = tazerBoostDuration.MinValue, max = tazerBoostDuration.MaxValue}));
            ModSettingsManager.AddOption(new CheckBoxOption(tazerEnableExtraJumps.Entry));
            ModSettingsManager.AddOption(new IntSliderOption(tazerExtraJumpCount.Entry, new IntSliderConfig {min = tazerExtraJumpCount.MinValue, max = tazerExtraJumpCount.MaxValue}));
            ModSettingsManager.AddOption(new CheckBoxOption(tazerEnableSpeedBoost.Entry));
            ModSettingsManager.AddOption(new StepSliderOption(tazerSpeedBoostPercent.Entry,  new StepSliderConfig {min = tazerSpeedBoostPercent.MinValue, max = tazerSpeedBoostPercent.MaxValue, increment = 1f}));
            ModSettingsManager.AddOption(new CheckBoxOption(tazerEnableAgile.Entry));
            // beacon cooldown related
            ModSettingsManager.AddOption(new CheckBoxOption(EnableBeaconCD.Entry));
            ModSettingsManager.AddOption(new IntSliderOption(HealingBeaconCD.Entry, new IntSliderConfig {min = HealingBeaconCD.MinValue, max = HealingBeaconCD.MaxValue}));
            ModSettingsManager.AddOption(new IntSliderOption(ShockingBeaconCD.Entry, new IntSliderConfig {min = ShockingBeaconCD.MinValue, max = ShockingBeaconCD.MaxValue}));
            ModSettingsManager.AddOption(new IntSliderOption(EquipmentBeaconCD.Entry, new IntSliderConfig {min = EquipmentBeaconCD.MinValue, max = EquipmentBeaconCD.MaxValue}));
            ModSettingsManager.AddOption(new IntSliderOption(HackingBeaconCD.Entry, new IntSliderConfig {min = HackingBeaconCD.MinValue, max = HackingBeaconCD.MaxValue}));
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
