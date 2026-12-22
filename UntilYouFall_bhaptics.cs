using HarmonyLib;
using MelonLoader;
using MyBhapticsTactsuit;
using System;
using System.Reflection;
using UnityEngine;

using Il2CppSG.Claymore.Armaments;
using Il2CppSG.Claymore.Armaments.Abilities;
using Il2CppSG.Claymore.Armory;
using Il2CppSG.Claymore.Combat.Blocking;
using Il2CppSG.Claymore.Combat.Combatants;
using Il2CppSG.Claymore.Combat.EnemyAttacks;
using Il2CppSG.Claymore.Entities;
using Il2CppSG.Claymore.Interaction;
using Il2CppSG.Claymore.Movement.Dash;
using Il2CppSG.Claymore.NPCs;

[assembly: MelonInfo(typeof(UntilYouFall_bhaptics.UntilYouFall_bhaptics), "UntilYouFall_bhaptics", UntilYouFall_bhaptics.UntilYouFall_bhaptics.ModVersion, "Florian Fahrenberger")]
[assembly: AssemblyVersion(UntilYouFall_bhaptics.UntilYouFall_bhaptics.ModVersion)]
[assembly: AssemblyFileVersion(UntilYouFall_bhaptics.UntilYouFall_bhaptics.ModVersion)]
[assembly: MelonGame("Schell Games", "UntilYouFall")]
// Patches are applied one by one in OnInitializeMelon, so a single missing method
// (game update) doesn't take all the other effects down with it.
[assembly: HarmonyDontPatchAll]

namespace UntilYouFall_bhaptics
{
    public class UntilYouFall_bhaptics : MelonMod
    {
        public const string ModVersion = "2.1.1";

        // Analysis mode for testing: forces event logging on and logs the details of every hit.
        // Set to false for the release build.
        public const bool AnalysisLogging = false;

        public static TactsuitVR tactsuitVr;

        private static MelonPreferences_Entry<bool> logEvents;

        // The local player, for the hits that don't come with a reference to it
        private static PlayerCombatant player = null;
        private static bool bulwarkActive = false;
        private static bool crushingLeft = false;

        public override void OnInitializeMelon()
        {
            var category = MelonPreferences.CreateCategory("UntilYouFall_bhaptics");
            logEvents = category.CreateEntry("LogHapticEvents", false, "Log every played bHaptics event and what triggered it (for debugging)");
            TactsuitVR.LogEvents = logEvents.Value || AnalysisLogging;

            // the startup heartbeat is played by TactsuitVR as soon as the bHaptics Player is connected
            tactsuitVr = new TactsuitVR();
            ApplyPatches();
        }

        private void ApplyPatches()
        {
            int ok = 0, failed = 0;
            foreach (Type type in typeof(UntilYouFall_bhaptics).GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (type.GetCustomAttributes(typeof(HarmonyPatch), false).Length == 0) continue;
                try
                {
                    HarmonyInstance.CreateClassProcessor(type).Patch();
                    ok++;
                }
                catch (Exception e)
                {
                    failed++;
                    LoggerInstance.Warning($"Could not apply {type.Name}: {e.Message}");
                }
            }
            LoggerInstance.Msg($"Applied {ok} patches, {failed} failed.");
        }

        public override void OnSceneWasInitialized(int buildIndex, string sceneName)
        {
            // Death's door can last into the next room, anything else ends the heartbeat
            if (player == null) tactsuitVr.StopHeartBeat();
            else UpdateHeartBeat(player.PlayerHealth);
        }

        #region Helpers

        // Analysis output (only in analysis mode)
        private static void Analysis(string msg)
        {
            if (AnalysisLogging) MelonLogger.Msg("[analysis] " + msg);
        }

        private static string Side(bool isLeft) => isLeft ? "_L" : "_R";

        // Arm pattern plus the separate one for the gloves. If the gloves are already part of the arm event
        // in the portal, just leave the "...Hands" event out there.
        private static void PlayArm(string effect, bool isLeft, float intensity = 1.0f)
        {
            tactsuitVr.PlaybackHaptics(effect + Side(isLeft), intensity);
            tactsuitVr.PlaybackOptional(effect + "Hands" + Side(isLeft), intensity);
        }

        private static void UpdateHeartBeat(PlayerHealth health)
        {
            if (health == null) return;
            if (health.IsOnDeathsDoor && !health.IsDead) tactsuitVr.StartHeartBeat();
            else tactsuitVr.StopHeartBeat();
        }

        // Where something is as seen from a transform, as pattern rotation: 0 = front, 90 = left, 180 = back, 270 = right
        private static float AngleTo(Transform from, Vector3 target)
        {
            Vector3 forward = from.forward;
            Vector3 position = from.position;
            double dx = target.x - position.x, dz = target.z - position.z;
            // looking straight up/down, or standing right on top of each other: no usable direction
            if (forward.x * forward.x + forward.z * forward.z < 0.0001f || dx * dx + dz * dz < 0.0001) return 0f;
            // Unity's yaw is clockwise seen from above, the bHaptics rotation counter-clockwise
            double clockwise = (Math.Atan2(dx, dz) - Math.Atan2(forward.x, forward.z)) * 180.0 / Math.PI;
            return (float)(((-clockwise) % 360.0 + 360.0) % 360.0);
        }

        // Direction of an attacker / projectile relative to where the player looks
        private static float HitAngle(PlayerCombatant hitPlayer, Vector3 source)
        {
            if (hitPlayer == null || hitPlayer.Head == null) return 0f;
            return AngleTo(hitPlayer.Head, source);
        }

        // Same direction relative to head and chest, to compare them in the log
        private static string DescribeDirection(PlayerCombatant hitPlayer, Vector3 source)
        {
            if (hitPlayer == null) return "no player";
            string text = "";
            if (hitPlayer.Head != null)
            {
                Vector3 head = hitPlayer.Head.position;
                text += $"angle from head {AngleTo(hitPlayer.Head, source):0}, height vs. head {source.y - head.y:0.00}";
            }
            if (hitPlayer.Chest != null) text += $", angle from chest {AngleTo(hitPlayer.Chest, source):0}";
            return text;
        }

        #endregion

        #region Taking damage

        [HarmonyPatch(typeof(PlayerCombatant), "OnEnable")]
        public class bhaptics_PlayerEnabled
        {
            [HarmonyPostfix]
            public static void Postfix(PlayerCombatant __instance)
            {
                player = __instance;
                bulwarkActive = false;
            }
        }

        // Melee hits. The game's own damage function is PlayerHealth.Damage(Enemy, float) -> float, but the block timing
        // has the whole attack in it (enemy, angles, direction), and this method doesn't return anything to the game.
        // Don't patch HandleAttack or OnPlayerHit instead: they take structs with references in them by value.
        [HarmonyPatch(typeof(PlayerDefense), "OnAttackHit")]
        public class bhaptics_MeleeHit
        {
            [HarmonyPostfix]
            public static void Postfix(PlayerDefense __instance, BlockTimingData blockTiming)
            {
                UpdateHeartBeat(__instance.health);

                PlayerCombatant hitPlayer = __instance.playerCombatant;
                AttackMessage attack = blockTiming.AttackMessage;
                Enemy enemy = attack.Enemy;
                float angle = enemy == null ? 0f : HitAngle(hitPlayer, enemy.transform.position);

                if (AnalysisLogging) LogMelee(blockTiming, attack, enemy, hitPlayer);

                if (bulwarkActive) tactsuitVr.PlaybackHaptics("Bulwark");
                // attacks that can't be blocked, only dodged
                else if (blockTiming.IsDodgePremonition) tactsuitVr.PlaybackHaptics("HitByHammer");
                else tactsuitVr.PlayBackHit("SlashDefault", angle, 0f);
            }

            private static void LogMelee(BlockTimingData blockTiming, AttackMessage attack, Enemy enemy, PlayerCombatant hitPlayer)
            {
                try
                {
                    string text = "Melee hit by " + (enemy == null ? "unknown" : enemy.name);
                    if (enemy != null) text += ", " + DescribeDirection(hitPlayer, enemy.transform.position);
                    text += $", AttackAngle {attack.AttackAngle:0}, DodgeAngle {attack.DodgeAngle:0}, dodge only: {blockTiming.IsDodgePremonition}, damage {attack.Damage:0.##}";
                    var block = attack.BlockAngle;
                    if (block != null) text += $", BlockAngle {block.Angle:0}";
                    var playable = attack.AttackPlayable?.TryCast<AttackPlayable>();
                    if (playable != null) text += $", direction {playable.AttackDirection}, arc {playable.ArcMinAngle:0}..{playable.ArcMaxAngle:0}";
                    Analysis(text);
                }
                catch (Exception e) { Analysis("Melee details failed: " + e.Message); }
            }
        }

        // Projectiles don't go through PlayerDefense.OnAttackHit
        [HarmonyPatch(typeof(EnemyProjectile), "DoPlayerDamage")]
        public class bhaptics_ProjectileHit
        {
            // Prefix: the projectile is still where it hit, and hasn't been put back into its pool
            [HarmonyPrefix]
            public static void Prefix(EnemyProjectile __instance)
            {
                // An exception in a prefix would keep the game's own method from running, so the player wouldn't take damage
                try
                {
                    Vector3 position = __instance.transform.position;
                    float angle = HitAngle(player, position);
                    if (AnalysisLogging) Analysis($"Projectile hit by {__instance.name}, " + DescribeDirection(player, position));

                    if (bulwarkActive) tactsuitVr.PlaybackHaptics("Bulwark");
                    else tactsuitVr.PlayBackHit(tactsuitVr.HasEvent("ProjectileHit") ? "ProjectileHit" : "SlashDefault", angle, 0f);
                }
                catch (Exception e) { MelonLogger.Warning("Projectile hit failed: " + e.Message); }
            }

            [HarmonyPostfix]
            public static void Postfix()
            {
                if (player != null) UpdateHeartBeat(player.PlayerHealth);
            }
        }

        // Spikes from the ground: these come from below, so there's no direction
        [HarmonyPatch(typeof(Il2CppSG.Claymore.Combat.GroundAttack.GroundAttack), "DoPlayerDamage")]
        public class bhaptics_GroundAttackHit
        {
            [HarmonyPrefix]
            public static void Prefix()
            {
                // see above
                try
                {
                    Analysis("Ground attack hit");
                    if (bulwarkActive) tactsuitVr.PlaybackHaptics("Bulwark");
                    else tactsuitVr.PlaybackOptional("GroundAttackHit", 1.0f, "HitByHammer");
                }
                catch (Exception e) { MelonLogger.Warning("Ground attack hit failed: " + e.Message); }
            }

            [HarmonyPostfix]
            public static void Postfix()
            {
                if (player != null) UpdateHeartBeat(player.PlayerHealth);
            }
        }

        [HarmonyPatch(typeof(PlayerDefense), "KnockbackPlayer")]
        public class bhaptics_Knockback
        {
            [HarmonyPostfix]
            public static void Postfix()
            {
                tactsuitVr.PlaybackHaptics("KnockBack");
            }
        }

        // Announces the ground attack, whether it hits or not
        [HarmonyPatch(typeof(GroundAttackPlayable), "Raise")]
        public class bhaptics_GroundAttack
        {
            [HarmonyPostfix]
            public static void Postfix()
            {
                tactsuitVr.PlaybackHaptics("GroundAttack");
            }
        }

        #endregion

        #region Health

        [HarmonyPatch(typeof(PlayerHealth), "OnHealthChanged")]
        public class bhaptics_HealthChanged
        {
            [HarmonyPostfix]
            public static void Postfix(PlayerHealth __instance, float hp)
            {
                bulwarkActive = false;
                if (hp >= 1.0f || __instance.IsDead) tactsuitVr.StopHeartBeat();
            }
        }

        [HarmonyPatch(typeof(PlayerHealth), "Restore")]
        public class bhaptics_Heal
        {
            [HarmonyPostfix]
            public static void Postfix()
            {
                tactsuitVr.PlaybackHaptics("Heal");
            }
        }

        [HarmonyPatch(typeof(BulwarkAbility), "OnActivationSuccess")]
        public class bhaptics_ActivateBulwark
        {
            [HarmonyPostfix]
            public static void Postfix()
            {
                bulwarkActive = true;
            }
        }

        #endregion

        #region Weapons

        [HarmonyPatch(typeof(Armament), "InitSummon")]
        public class bhaptics_SummonWeapon
        {
            [HarmonyPostfix]
            public static void Postfix(PlayerHand summoningHand)
            {
                PlayArm("SummonWeapon", IsLeft(summoningHand));
            }
        }

        // Hitting something with the weapon
        [HarmonyPatch(typeof(MeleeWeapon), "GetForceRating", new Type[] { typeof(Il2CppSG.Claymore.HitSystem.HitData.HitQualityType) })]
        public class bhaptics_WeaponHit
        {
            [HarmonyPostfix]
            public static void Postfix(MeleeWeapon __instance, float __result)
            {
                if (__result <= 1.0f) return;
                float intensity = __result / 10.0f + 0.02f;
                bool isLeft = __instance.armament.BoundHand == __instance.HoldingPlayer.LeftHand;
                PlayArm("Block", isLeft, intensity);
                if (__instance.armament.isHeldInTwoHands) PlayArm("Block", !isLeft, intensity * 0.5f);
            }
        }

        [HarmonyPatch(typeof(PlayerDefense), "OnAttackBlocked")]
        public class bhaptics_AttackBlocked
        {
            [HarmonyPostfix]
            public static void Postfix(AttackBlocker blocker)
            {
                bool isLeft = blocker == blocker.HoldingPlayer.leftBlocker;
                PlayBlock(isLeft, 1.0f);
                if (blocker.armament.isHeldInTwoHands) PlayBlock(!isLeft, 0.5f);
            }

            private static void PlayBlock(bool isLeft, float intensity)
            {
                PlayArm("Block", isLeft, intensity);
                tactsuitVr.PlaybackHaptics("BlockVest" + Side(isLeft), intensity);
            }
        }

        [HarmonyPatch(typeof(ArmamentAbilityUser), "OnSuperActivated")]
        public class bhaptics_SuperActivated
        {
            [HarmonyPostfix]
            public static void Postfix(ArmamentAbilityUser __instance)
            {
                bool isLeft = __instance.HoldingPlayer.LeftHand == __instance.armament.BoundHand;
                PlayArm("CrushCrystal", isLeft);
                tactsuitVr.PlaybackHaptics("ActivateSuper" + Side(isLeft));
            }
        }

        [HarmonyPatch(typeof(WeaponRackSlot), "OnEnable")]
        public class bhaptics_WeaponRack
        {
            [HarmonyPostfix]
            public static void Postfix()
            {
                // every slot of the rack triggers this at the same time
                if (!tactsuitVr.IsPlayingTimed("RiseAgain")) tactsuitVr.PlaybackHaptics("RiseAgain");
            }
        }

        #endregion

        #region Crystals and movement

        private static bool IsLeft(PlayerHand hand) => hand != null && hand.name == "PlayerHandLeft";

        [HarmonyPatch(typeof(CrushInteractable), "OnCrushStart")]
        public class bhaptics_CrushStart
        {
            [HarmonyPostfix]
            public static void Postfix(CrushInteractable __instance)
            {
                crushingLeft = IsLeft(__instance.crushingHand);
                PlayArm("CrushCrystal", crushingLeft);
            }
        }

        [HarmonyPatch(typeof(CrushInteractable), "OnCancelCrush")]
        public class bhaptics_CrushCancel
        {
            [HarmonyPostfix]
            public static void Postfix()
            {
                tactsuitVr.StopHapticFeedback("CrushCrystal" + Side(crushingLeft));
                tactsuitVr.StopHapticFeedback("CrushCrystalHands" + Side(crushingLeft));
            }
        }

        [HarmonyPatch(typeof(CrushInteractable), "FinishCrush")]
        public class bhaptics_CrushComplete
        {
            [HarmonyPostfix]
            public static void Postfix()
            {
                tactsuitVr.PlaybackHaptics("CrystalCrushed" + Side(crushingLeft));
            }
        }

        [HarmonyPatch(typeof(PlayerDash), "OnDashForward")]
        public class bhaptics_DashForward
        {
            [HarmonyPostfix]
            public static void Postfix()
            {
                tactsuitVr.PlaybackHaptics("DashForward");
            }
        }

        #endregion
    }
}
