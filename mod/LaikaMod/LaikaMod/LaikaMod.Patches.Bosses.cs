using HarmonyLib;
using Laika.Persistence;
using System;


public partial class LaikaMod
{
    // v0.1.7: preserve Dash in all four Caterpillar arenas. Dash's unscaled
    // transform tween can outlive PrepareToKill's exit teleport. A second risk
    // is skipping a last-module trigger while the bike uses NoContacts layers.
    // These repairs do not change CanUse, input, cooldown, damage or item checks.
    internal static bool IsCaterpillarArena(string name)
    {
        return name == "Boss_01_part_01" || name == "Boss_01_part_02" ||
               name == "Boss_01_part_03" || name == "Boss_01_part_04_Final";
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DashPowerUp, CaterpillarDashContext>
        CaterpillarDashes = new System.Runtime.CompilerServices.ConditionalWeakTable<DashPowerUp, CaterpillarDashContext>();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Boss_01_Module, CaterpillarModuleReceipt>
        CaterpillarModules = new System.Runtime.CompilerServices.ConditionalWeakTable<Boss_01_Module, CaterpillarModuleReceipt>();
    private static readonly System.Reflection.MethodInfo CaterpillarModuleEnter =
        typeof(Boss_01_Module).GetMethod("OnTriggerEnter2D", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
    private static readonly System.Reflection.FieldInfo CaterpillarModuleManager =
        typeof(Boss_01_Module).GetField("bossManager", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
    private static readonly System.Reflection.FieldInfo CaterpillarModuleLast =
        typeof(Boss_01_Module).GetField("lastModule", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

    // Weak keys avoid keeping destroyed bikes/modules alive across scenes. Session,
    // scene and bike identity are checked again before any delayed work is applied.
    private sealed class CaterpillarDashContext
    {
        internal DashPowerUp Dash;
        internal BikeManager Bike;
        internal object Session;
        internal int SceneHandle;
        internal bool Started;
        internal float MaximumDistance;
        internal UnityEngine.Vector3 StartPosition;
        internal Boss_01_Manager ExitBoss;
        internal Boss_01_Head ExitHead;
        internal UnityEngine.Vector3 ExitPosition;
        internal UnityEngine.Quaternion ExitRotation;

        internal bool IsCurrent()
        {
            return Dash != null && Bike != null && SessionState != null && SessionState.APEnabled &&
                   object.ReferenceEquals(Session, SessionState) &&
                   UnityEngine.SceneManagement.SceneManager.GetActiveScene().handle == SceneHandle &&
                   MonoSingleton<PlayerManager>.Instance != null &&
                   MonoSingleton<PlayerManager>.Instance.CurrentBike == Bike;
        }

        internal void Detach()
        {
            if (Dash != null)
            {
                Dash.onDashStart -= OnStart;
                Dash.onDashEnd -= OnEnd;
                CaterpillarDashes.Remove(Dash);
            }
        }

        internal void OnStart()
        {
            if (!IsCurrent()) return;
            Started = true;
            StartPosition = Bike.transform.position;
        }

        internal void OnEnd()
        {
            // Run after vanilla has finished the movement and restored its layers
            // and time flag. Never kill the tween and bypass that cleanup callback.
            try
            {
                if (!IsCurrent()) return;
                if (ExitBoss != null)
                {
                    // A respawn/restart creates a new head or restores health. Do
                    // not teleport a new attempt using the previous attempt's exit.
                    if (ExitBoss.Head == ExitHead && ExitBoss.HealthController != null &&
                        ExitBoss.HealthController.Health <= 0)
                    {
                        Bike.transform.position = ExitPosition;
                        Bike.transform.rotation = ExitRotation;
                        var body = Bike.GetComponentInChildren<UnityEngine.Rigidbody2D>();
                        if (body != null)
                        {
                            body.velocity = UnityEngine.Vector2.zero;
                            body.angularVelocity = 0f;
                        }
                        LogInfo("CATERPILLAR DASH REPAIR: preserved exit teleport after Dash completed.");
                    }
                    // Do not sweep the long line between the arena and exit island.
                    return;
                }
                if (Started) ReplayMissedCaterpillarModule(this);
            }
            catch (Exception ex)
            {
                LogWarning("CATERPILLAR DASH REPAIR: " + ex);
            }
            finally { Detach(); }
        }
    }

    // PowerUpC returns an iterator before charge/movement starts. Register here,
    // rather than when the bike spawns: it covers existing bikes and arena entry.
    // A new attempt detaches an abandoned charge from the same bike first.
    [HarmonyPatch(typeof(DashPowerUp), "PowerUpC")]
    public class CaterpillarDash_BeginPatch
    {
        static void Postfix(DashPowerUp __instance, float ___dashDistance)
        {
            CaterpillarDashContext old;
            if (CaterpillarDashes.TryGetValue(__instance, out old)) old.Detach();
            if (SessionState == null || !SessionState.APEnabled) return;
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            if (!IsCaterpillarArena(scene.name)) return;
            var player = MonoSingleton<PlayerManager>.Instance;
            if (player == null || player.CurrentBike == null || player.CurrentBike.Dash != __instance) return;
            var context = new CaterpillarDashContext {
                Dash = __instance, Bike = player.CurrentBike, Session = SessionState, SceneHandle = scene.handle,
                MaximumDistance = ___dashDistance
            };
            CaterpillarDashes.Add(__instance, context);
            __instance.onDashStart += context.OnStart;
            __instance.onDashEnd += context.OnEnd;
        }
    }

    // Snapshot only the exit chosen by the real defeat routine. No guessed exit
    // coordinates, synthetic kills, reward grants or changes to the recovery journal.
    [HarmonyPatch(typeof(Boss_01_Manager), "PrepareToKill")]
    public class CaterpillarDash_ExitPatch
    {
        static void Postfix(Boss_01_Manager __instance, Boss_01_Module ___endModule)
        {
            if (___endModule == null || __instance == null ||
                __instance.HealthController == null || __instance.HealthController.Health > 0) return;
            var player = MonoSingleton<PlayerManager>.Instance;
            if (player == null || player.CurrentBike == null || player.CurrentBike.Dash == null) return;
            CaterpillarDashContext context;
            if (!CaterpillarDashes.TryGetValue(player.CurrentBike.Dash, out context) || !context.IsCurrent()) return;
            context.ExitBoss = __instance;
            context.ExitHead = __instance.Head;
            context.ExitPosition = context.Bike.transform.position;
            context.ExitRotation = context.Bike.transform.rotation;
            LogInfo("CATERPILLAR DASH REPAIR: defeat overlapped a Dash; recorded vanilla exit position.");
        }
    }

    private sealed class CaterpillarModuleReceipt
    {
        internal Boss_01_Head Head;
        internal bool Generated;
    }

    // Each generated last module should append the next track once per attempt.
    // This also prevents a late physics callback duplicating a replayed crossing.
    // Only commit the receipt when vanilla actually appended modules successfully.
    public struct CaterpillarModuleCall
    {
        public Boss_01_Manager Manager;
        public Boss_01_Head Head;
        public int Count;
    }

    [HarmonyPatch(typeof(Boss_01_Module), "OnTriggerEnter2D")]
    public class CaterpillarDash_ModuleOncePatch
    {
        static bool Prefix(Boss_01_Module __instance, UnityEngine.Collider2D __0,
            bool ___lastModule, Boss_01_Manager ___bossManager, out CaterpillarModuleCall __state)
        {
            __state = default(CaterpillarModuleCall);
            if (SessionState == null || !SessionState.APEnabled || !___lastModule ||
                !IsCaterpillarArena(UnityEngine.SceneManagement.SceneManager.GetActiveScene().name)) return true;
            var player = MonoSingleton<PlayerManager>.Instance;
            if (player == null || player.CurrentBike == null || __0 == null ||
                __0.transform != player.CurrentBike.transform || ___bossManager == null) return true;
            var receipt = CaterpillarModules.GetValue(__instance, key => new CaterpillarModuleReceipt());
            if (receipt.Generated && receipt.Head == ___bossManager.Head) return false;
            __state = new CaterpillarModuleCall {
                Manager = ___bossManager, Head = ___bossManager.Head,
                Count = ___bossManager.InstantiatedBossModules.Count
            };
            return true;
        }

        static void Postfix(Boss_01_Module __instance, CaterpillarModuleCall __state)
        {
            if (__state.Manager == null || __state.Manager.InstantiatedBossModules.Count <= __state.Count) return;
            var receipt = CaterpillarModules.GetValue(__instance, key => new CaterpillarModuleReceipt());
            receipt.Head = __state.Head;
            receipt.Generated = true;
        }
    }

    private static void ReplayMissedCaterpillarModule(CaterpillarDashContext context)
    {
        // A line query detects a crossed trigger even if neither endpoint overlaps
        // it. Explicit filtering leaves the global physics/collision settings alone.
        // Only last-module track triggers are replayed, never arbitrary interactables.
        var end = context.Bike.transform.position;
        float distanceSquared = (end - context.StartPosition).sqrMagnitude;
        // Reject scene-local teleports/respawns, which are not a traversed dash.
        float limit = context.MaximumDistance + 2f;
        if (context.MaximumDistance <= 0f || distanceSquared < 0.0001f ||
            distanceSquared > limit * limit) return;
        var collider = context.Bike.GetComponent<UnityEngine.Collider2D>();
        if (collider == null || !collider.enabled) return;
        var filter = new UnityEngine.ContactFilter2D { useTriggers = true };
        var hits = new System.Collections.Generic.List<UnityEngine.RaycastHit2D>();
        UnityEngine.Physics2D.Linecast(context.StartPosition, end, filter, hits);
        hits.Sort((a, b) => a.fraction.CompareTo(b.fraction));
        foreach (var hit in hits)
        {
            if (hit.collider == null || !hit.collider.isTrigger) continue;
            var module = hit.collider.GetComponent<Boss_01_Module>();
            if (module == null || !module.isActiveAndEnabled ||
                module.gameObject.scene.handle != context.SceneHandle ||
                !(bool)CaterpillarModuleLast.GetValue(module)) continue;
            var manager = module.GetComponentInParent<Boss_01_Manager>();
            if (manager == null || manager.Head == null || manager.Head.ExitMode ||
                manager.HealthController == null || manager.HealthController.Health <= 0 ||
                manager.InstantiatedBossModules.Count == 0) continue;
            var receipt = CaterpillarModules.GetValue(module, key => new CaterpillarModuleReceipt());
            if (receipt.Generated && receipt.Head == manager.Head) continue;
            // Match Start() for a newly spawned module whose Start has not run yet.
            CaterpillarModuleManager.SetValue(module, manager);
            int count = manager.InstantiatedBossModules.Count;
            CaterpillarModuleEnter.Invoke(module, new object[] { collider });
            if (manager.InstantiatedBossModules.Count > count)
                LogInfo("CATERPILLAR DASH REPAIR: recovered a crossed track trigger: " + module.name);
        }
    }

    // Boss Harmony patches.
    // These send boss-defeat AP checks and prevent completed boss encounters from restarting incorrectly.
    // Tracks boss clears through progression achievement keys.
    // Boss kill completion is persisted by the game as achievement-style flags.
    [HarmonyPatch(typeof(ProgressionData), "SetAchievement", new Type[] { typeof(string), typeof(bool), typeof(bool) })]
    public class BossAchievementPatch
    {
        static void Prefix(string name, bool value, bool reset)
        {
            if (string.IsNullOrEmpty(name))
                return;

            if (!value || reset)
                return;

            if (name != "B_BOSS_00_DEFEATED" &&
                name != "B_BOSS_01_DEFEATED" &&
                name != "B_BOSS_ROSCO_DEFEATED" &&
                name != "B_BOSS_02_DEFEATED" &&
                name != "B_BOSS_03_DEFEATED" &&
                name != "BOSS_04_DEFEATED")
            {
                return;
            }

            if (LaikaMod.IsGrantingAPItem)
            {
                LaikaMod.LogInfo($"BOSS CLEAR IGNORED during AP item grant: name={name}, value={value}, reset={reset}");
                return;
            }

            LaikaMod.LogInfo($"BOSS CLEAR DETECTED: name={name}, value={value}, reset={reset}");

            APLocationDefinition locationDefinition;
            if (!LaikaMod.TryGetLocationDefinition(name, out locationDefinition))
            {
                LaikaMod.LogWarning($"BossAchievementPatch: no AP location definition found for name={name}");
                return;
            }

            LaikaMod.TrySendLocationCheck(locationDefinition, "BossAchievementPatch");
            if (name == "B_BOSS_00_DEFEATED") CheckFirstWeapon("A Hundred Hungry Beaks");
        }
    }

    [HarmonyPatch(typeof(Ending_Sequence), "DestroyBomb")]
    public class EndingSequence_DestroyBomb_APGoalPatch
    {
        static void Prefix()
        {
            LaikaMod.LogInfo("GOAL VERIFY: Ending_Sequence.DestroyBomb fired. Evaluating configured AP goal.");
            LaikaMod.ReportLaikaGoalComplete("Ending_Sequence.DestroyBomb");
        }
    }

    [HarmonyPatch(typeof(Boss_01_Manager), "Restart")]
    public class Boss01Manager_Restart_APPreventRestartAfterDefeatPatch
    {
        static bool Prefix(Boss_01_Manager __instance)
        {
            try
            {
                if (__instance == null)
                    return true;

                if (LaikaMod.SessionState == null || !LaikaMod.SessionState.APEnabled)
                    return true;

                if (MonoSingleton<ProgressionManager>.Instance == null ||
                    MonoSingleton<ProgressionManager>.Instance.ProgressionData == null)
                    return true;

                if (MonoSingleton<ProgressionManager>.Instance.ProgressionData.GetAchievementCompleted("B_BOSS_01_DEFEATED"))
                {
                    LaikaMod.LogInfo(
                        "BOSS_01: blocked Restart because Caterpillar is already defeated. " +
                        "This prevents post-kill transition/restart looping."
                    );

                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                LaikaMod.LogWarning($"Boss01Manager_Restart_APPreventRestartAfterDefeatPatch exception:\n{ex}");
                return true;
            }
        }
    }

    [HarmonyPatch(typeof(Boss_01_Launcher), "Interact")]
    public class Boss01Launcher_Interact_APPreventRelaunchAfterDefeatPatch
    {
        static bool Prefix()
        {
            try
            {
                if (LaikaMod.SessionState == null || !LaikaMod.SessionState.APEnabled)
                    return true;

                if (MonoSingleton<ProgressionManager>.Instance == null ||
                    MonoSingleton<ProgressionManager>.Instance.ProgressionData == null)
                    return true;

                if (MonoSingleton<ProgressionManager>.Instance.ProgressionData.GetAchievementCompleted("B_BOSS_01_DEFEATED"))
                {
                    LaikaMod.LogInfo("BOSS_01: blocked launcher interaction because Caterpillar is already defeated.");
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                LaikaMod.LogWarning($"Boss01Launcher_Interact_APPreventRelaunchAfterDefeatPatch exception:\n{ex}");
                return true;
            }
        }
    }

    [HarmonyPatch(typeof(Boss_00), "OnEndingVideoEnd")]
    public class Boss00VerifyPatch
    {
        static void Prefix()
        {
            LaikaMod.LogInfo("BOSS VERIFY: Boss_00.OnEndingVideoEnd fired.");
        }
    }

    [HarmonyPatch(typeof(Boss_01_Manager), "PrepareToKill")]
    public class Boss01VerifyPatch
    {
        static void Prefix()
        {
            LaikaMod.LogInfo("BOSS VERIFY: Boss_01_Manager.PrepareToKill fired.");
        }
    }

    [HarmonyPatch(typeof(Boss_02), "OnEndingSequenceEnds")]
    public class Boss02VerifyPatch
    {
        static void Prefix()
        {
            LaikaMod.LogInfo("BOSS VERIFY: Boss_02.OnEndingSequenceEnds fired.");
        }
    }

    [HarmonyPatch(typeof(Boss_02_LighthouseManager), "DefeatBoss")]
    public class Boss02LighthouseVerifyPatch
    {
        static void Prefix()
        {
            LaikaMod.LogInfo("BOSS VERIFY: Boss_02_LighthouseManager.DefeatBoss fired.");
        }
    }

    [HarmonyPatch(typeof(Boss_03), "Defeated")]
    public class Boss03VerifyPatch
    {
        static void Prefix()
        {
            LaikaMod.LogInfo("BOSS VERIFY: Boss_03.Defeated fired.");
        }
    }

    [HarmonyPatch(typeof(Boss_04), "Kill")]
    public class Boss04VerifyPatch
    {
        static void Prefix()
        {
            LaikaMod.LogInfo("BOSS VERIFY: Boss_04.Kill fired.");
        }
    }
}