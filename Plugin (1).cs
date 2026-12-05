using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using EFT;
using EFT.Animations;
using EFT.InventoryLogic;
using HarmonyLib;
using UnityEngine;

namespace IronSightsWithOptics
{
    [BepInPlugin("local.ironsightswithoptics", "Iron Sights With Optics", "1.0.0")]
    public class Plugin : BaseUnityPlugin
    {
        internal static ManualLogSource Log;
        internal static ConfigEntry<string> WeaponIds;
        internal static ConfigEntry<bool> AllWeapons, SetupSightPair, DebugLog;

        // ID из en.json (SPT 4.1.6)
        const string DefaultIds =
            "5644bd2b4bdc2d3b4c8b4572," + // AK-74N
            "5ab8e9fcd8ce870019439434," + // AKS-74N
            "5ac4cd105acfc40016339859," + // AK-74M
            "5ac66cb05acfc40198510a10," + // AK-101
            "5ac66d015acfc400180ae6e4," + // AK-102
            "5ac66d2e5acfc43b321d4b53," + // AK-103
            "5ac66d725acfc43b321d4b60," + // AK-104
            "5ac66d9b5acfc4001633997a," + // AK-105
            "5ae08f0a5acfc408fb1398a1," + // Mosin (Sniper)
            "5bfd297f0db834001a669119," + // Mosin (Infantry)
            "5c46fbd72e2216398b5a8c9c," + // SVDS
            "574d967124597745970e7c94," + // SKS
            "587e02ff24597743df3deaeb," + // OP-SKS
            "5a38e6bac4a2826c6e06d79b," + // TOZ-106
            "57c44b372459772d2b39b8ce," + // AS VAL
            "57838ad32459774a17445cd2," + // VSS Vintorez
            "644674a13d52156624001fbc," + // 9A-91
            "645e0c6b3b381ede770e1cc9," + // VSK-94
            "651450ce0e00edc794068371," + // SR-3M Vikhr
            "628a60ae6b1d481ff772e9c8," + // RD-704
            "674d6121c09f69dfb201a888," + // Velociraptor
            "5c501a4d2e221602b412b540," + // VPO-101 Vepr-Hunter
            "576165642459773c7a400233," + // Saiga-12K ver.10
            "59984ab886f7743e98271174";   // PP-19-01 Vityaz

        static HashSet<string> _ids;
        static string _idsSource;

        void Awake()
        {
            Log = Logger;
            WeaponIds = Config.Bind("General", "WeaponIds", DefaultIds,
                "ID оружия через запятую: АК-74Н, АКС-74Н, АК-74М, АК-101..105, Мосин (2 шт.), СВДС, СКС, ОП-СКС, ТОЗ-106, АС Вал, ВСС, 9А-91, ВСК-94, СР-3М Вихрь, RD-704, Velociraptor, ВПО-101, Сайга-12К исп.10, ПП-19-01 Витязь");
            AllWeapons = Config.Bind("General", "ApplyToAllWeapons", false,
                "Включить для любого оружия (список ID игнорируется)");
            SetupSightPair = Config.Bind("General", "SetupSightPair", true,
                "Пересчитывать пару мушка/целик после добавления режима (как делает игра для оружия без оптики). Если прицеливание через оптику ведёт себя странно, выключи");
            DebugLog = Config.Bind("General", "DebugLog", false, "Писать в лог, что делает плагин");

            new Harmony("local.ironsightswithoptics").PatchAll(typeof(Plugin).Assembly);
            Log.LogInfo("Iron Sights With Optics loaded");
        }

        internal static bool Allowed(string templateId)
        {
            if (AllWeapons.Value) return true;
            if (_ids == null || _idsSource != WeaponIds.Value)
            {
                _idsSource = WeaponIds.Value;
                _ids = new HashSet<string>(
                    (_idsSource ?? "").Split(new[] { ',', ';', ' ', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
                        .Select(x => x.Trim().ToLowerInvariant()));
            }
            return _ids.Contains(templateId.ToLowerInvariant());
        }
    }

    // Подсвод underbarrel: method_10 тоже вызывает method_11, там режим целика не нужен
    [HarmonyPatch(typeof(ProceduralWeaponAnimation), nameof(ProceduralWeaponAnimation.method_10))]
    static class UnderbarrelFlagPatch
    {
        static void Prefix() { Method11Patch.InUnderbarrel = true; }
        static void Finalizer() { Method11Patch.InUnderbarrel = false; }
    }

    // Игра добавляет механический прицел в список режимов только если нет ни одного
    // оптического прицела, смотрящего вперёд (ветка "if (!flag)" в FindAimTransforms).
    // Режим целика добавляем ПЕРЕД method_11 (последний шаг FindAimTransforms):
    //  - method_11 вызывает событие AvailableScopesChanged, на которое подписан
    //    ValidateCurrentScopeIndex; если режима в списке ещё нет, он сбрасывает сохранённый AimIndex;
    //  - CycleScopes и GetSightStateAfterChangeMagnification считают индексы режимов в порядке
    //    прицелов в AllSlots, поэтому режим целика вставляем на соответствующее место, а не в конец.
    [HarmonyPatch(typeof(ProceduralWeaponAnimation), nameof(ProceduralWeaponAnimation.method_11))]
    static class Method11Patch
    {
        internal static bool InUnderbarrel;

        static readonly FieldInfo CcvField = AccessTools.Field(typeof(ProceduralWeaponAnimation), "_ccv");
        static readonly FieldInfo DataField = AccessTools.Field(typeof(ProceduralWeaponAnimation), "_firearmAnimationData");
        static readonly FieldInfo GrenadeModeField = AccessTools.Field(typeof(ProceduralWeaponAnimation), "_isGrenadeMode");

        static void Prefix(ProceduralWeaponAnimation __instance)
        {
            try
            {
                var pwa = __instance;
                if (InUnderbarrel) return;
                if (GrenadeModeField != null && (bool)GrenadeModeField.GetValue(pwa)) return;

                var ccv = CcvField.GetValue(pwa) as ContainerCollectionView;
                var data = DataField.GetValue(pwa) as IFirearmAnimationDataRepresenter;
                Weapon weapon = data != null ? data.Weapon : null;
                if (ccv == null || weapon == null) return;
                if (!Plugin.Allowed(weapon.TemplateId.ToString())) return;

                var list = pwa.ScopeAimTransforms;
                // нет прицелов вообще или механика уже на месте (оружие без оптики) - ничего не делаем
                if (list == null || list.Count == 0 || list.Any(s => s.AlignIfAvailable)) return;

                ProceduralWeaponAnimation.SightNBone iron = FindIronSightEntry(pwa, ccv, list);
                if (iron == null)
                {
                    if (Plugin.DebugLog.Value)
                        Plugin.Log.LogInfo("[ironsights] no iron sight bone found for " + weapon.TemplateId);
                    return;
                }

                int index = InsertIndex(weapon, list, iron.Mod);
                list.Insert(index, iron);
                if (pwa.FirstPersonPointOfView && Plugin.SetupSightPair.Value)
                    pwa.method_15();

                if (Plugin.DebugLog.Value)
                    Plugin.Log.LogInfo("[ironsights] added iron sight mode for " + weapon.TemplateId +
                                       " at index " + index + ", modes: " + list.Count);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("[ironsights] " + e);
            }
        }

        // Место режима в списке = после всех режимов прицелов, стоящих в AllSlots раньше этого целика
        static int InsertIndex(Weapon weapon, List<ProceduralWeaponAnimation.SightNBone> list, SightComponent ironMod)
        {
            if (ironMod == null) return list.Count;
            var sights = weapon.AllSlots
                .Select(s => s.ContainedItem)
                .Where(i => i != null)
                .Select(i => i.GetItemComponent<SightComponent>())
                .Where(c => c != null)
                .ToList();
            int pos = sights.IndexOf(ironMod);
            if (pos < 0) return list.Count;
            int index = 0;
            foreach (var e in list)
            {
                if (e.Mod == null) continue;
                int p = sights.IndexOf(e.Mod);
                if (p >= 0 && p < pos) index++;
            }
            return Math.Min(index, list.Count);
        }

        static ProceduralWeaponAnimation.SightNBone FindIronSightEntry(
            ProceduralWeaponAnimation pwa, ContainerCollectionView ccv, List<ProceduralWeaponAnimation.SightNBone> list)
        {
            // 1) съёмные целик/мушка (слоты с IronSight), как в оригинальной ветке !flag
            var slots = ccv.ContainerBones.Keys.OfType<Slot>()
                .Where(s => s.ContainedItem is IronSight)
                .OrderBy(s => s.ContainedItem.Name);
            foreach (Slot slot in slots)
            {
                Transform bone = ccv.GetBoneForSlot(slot);
                if (bone == null) continue;
                Transform aim = TransformTools.FindTransform(bone, "mod_aim_camera");
                if (aim == null || !pwa.ScopeRotationWithinLimits(aim)) continue;
                return new ProceduralWeaponAnimation.SightNBone
                {
                    Bone = aim,
                    Mod = slot.ContainedItem.GetItemComponent<SightComponent>(),
                    AlignIfAvailable = true
                };
            }

            // 2) встроенные прицельные приспособления оружия (например, ТОЗ-106):
            //    ищем mod_aim_camera, который не принадлежит ни одному установленному модулю
            Transform root = pwa.HandsContainer != null ? pwa.HandsContainer.WeaponRootAnim : null;
            if (root == null) return null;
            var mounted = new List<Transform>();
            foreach (Slot slot in ccv.ContainerBones.Keys.OfType<Slot>())
            {
                if (slot.ContainedItem == null) continue;
                try { Transform b = ccv.GetBoneForSlot(slot); if (b != null) mounted.Add(b); } catch { }
            }
            foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
            {
                if (t.name != "mod_aim_camera" && t.name != "aim_camera") continue;
                if (list.Any(s => s.Bone == t)) continue;
                if (mounted.Any(b => t == b || t.IsChildOf(b))) continue;
                if (!pwa.ScopeRotationWithinLimits(t)) continue;
                return new ProceduralWeaponAnimation.SightNBone { Bone = t, Mod = null, AlignIfAvailable = true };
            }
            return null;
        }
    }
}
