using System;
using System.Collections.Generic;
using System.Text;
using RimWorld;
using TorannMagic.AetherFlow;
using UnityEngine;
using Verse;

namespace TorannMagic.AetherEcology
{
    public class AetherFloraExtension : DefModExtension
    {
        public int preferredImpuritySlot = -1; // 0=Necrotic, 1=Wild, 2=Anima, 3=Void
        public float minPreferredStrength = 0.05f;
        public float minPreferredDensity = -1f;
        public float maxPreferredDensity = -1f;
        public float affinityGrowthMult = 1.65f;
        public float baseGrowthMult = 0.85f;
        public bool purifiesNecrotic;
        public float wildSparkChance;
    }

    public class Plant_AetherFlora : Plant
    {
        private AetherFloraExtension ext;
        private AetherFloraExtension FloraExt => ext ??= def.GetModExtension<AetherFloraExtension>();

        public override void TickLong()
        {
            base.TickLong();
            if (!Spawned || Map == null || FloraExt == null) return;
            var flow = MapComponent_AetherFlow.For(Map);
            var solver = flow?.Solver;
            if (solver == null || !solver.InBounds(Position.x, Position.z)) return;

            int idx = solver.CellToIndex(Position.x, Position.z);
            LocalAetherCellSample s = flow.SampleCell(Position);
            bool inAffinity = false;
            if (FloraExt.preferredImpuritySlot >= 0)
            {
                float imp = GetImpurity(s, FloraExt.preferredImpuritySlot);
                inAffinity = imp >= FloraExt.minPreferredStrength
                    || (FloraExt.preferredImpuritySlot == TMAetherImpurityRegistry.SlotVoidHaze && s.Density < 0.35f);
            }
            if (!inAffinity && (FloraExt.minPreferredDensity >= 0f || FloraExt.maxPreferredDensity >= 0f))
            {
                bool minOk = FloraExt.minPreferredDensity < 0f || s.Density >= FloraExt.minPreferredDensity;
                bool maxOk = FloraExt.maxPreferredDensity < 0f || s.Density <= FloraExt.maxPreferredDensity;
                inAffinity = minOk && maxOk;
            }

            float mult = inAffinity ? FloraExt.affinityGrowthMult : FloraExt.baseGrowthMult;
            // Resonance Planter nearby boosts growth gently without breaking balance
            if (HasNearbyResonancePlanter(Map, Position))
                mult += 0.25f;

            // Optional Elemental-Aether channel synergies (slots 4-7, zero dependency)
            int sFire = TMAetherImpurityRegistry.GetSlotIndex("TM_EA_Impurity_Fire");
            int sFrost = TMAetherImpurityRegistry.GetSlotIndex("TM_EA_Impurity_Frost");
            int sLightning = TMAetherImpurityRegistry.GetSlotIndex("TM_EA_Impurity_Lightning");
            int sGale = TMAetherImpurityRegistry.GetSlotIndex("TM_EA_Impurity_Gale");
            bool fireActive = sFire >= 0 && s.GetImpurity(sFire) >= 0.12f;
            bool frostActive = sFrost >= 0 && s.GetImpurity(sFrost) >= 0.12f;
            bool lightningActive = sLightning >= 0 && s.GetImpurity(sLightning) >= 0.12f;
            bool galeActive = sGale >= 0 && s.GetImpurity(sGale) >= 0.12f;

            if (fireActive && def.defName is "TM_AE_AmberHop" or "TM_AE_Lightleaf")
                mult += 0.20f;
            if (lightningActive && def.defName == "TM_AE_Wildbloom")
                mult += 0.15f;

            if (mult > 1f && Growth < 1f && def.plant.growDays > 0f)
            {
                float baseDelta = 2000f / (def.plant.growDays * 60000f);
                Growth = Mathf.Clamp01(Growth + baseDelta * (mult - 1f));
            }

            if (FloraExt.purifiesNecrotic && Growth > 0.35f)
            {
                solver.ConsumeImpurityImmediate(idx, TMAetherImpurityRegistry.SlotNecrotic, 0.015f);
                solver.AddImpurityImmediate(idx, TMAetherImpurityRegistry.SlotAnimaGrace, frostActive ? 0.020f : 0.012f);
            }

            float sparkChance = lightningActive ? FloraExt.wildSparkChance * 1.5f : FloraExt.wildSparkChance;
            if (sparkChance > 0f && s.Impurity1 > 0.45f && Rand.Chance(sparkChance))
            {
                FleckMaker.ThrowMicroSparks(Position.ToVector3Shifted(), Map);
                solver.AddDensityImmediate(idx, 0.08f);
            }

            if (galeActive && FloraExt.preferredImpuritySlot >= 0)
            {
                IntVec3 neighbor = Position + GenAdj.CardinalDirections[Rand.Range(0, 4)];
                if (neighbor.InBounds(Map) && solver.InBounds(neighbor.x, neighbor.z))
                    solver.AddImpurityImmediate(solver.CellToIndex(neighbor.x, neighbor.z), FloraExt.preferredImpuritySlot, 0.01f);
            }
        }

        private static float GetImpurity(LocalAetherCellSample s, int slot) => slot switch
        {
            TMAetherImpurityRegistry.SlotNecrotic => s.Impurity0,
            TMAetherImpurityRegistry.SlotWildSurge => s.Impurity1,
            TMAetherImpurityRegistry.SlotAnimaGrace => s.Impurity2,
            TMAetherImpurityRegistry.SlotVoidHaze => s.Impurity3,
            _ => 0f
        };

        private static bool HasNearbyResonancePlanter(Map map, IntVec3 pos)
        {
            int rad = Building_ResonancePlanter.EffectRadius;
            for (int dx = -rad; dx <= rad; dx++)
            for (int dz = -rad; dz <= rad; dz++)
            {
                IntVec3 c = new IntVec3(pos.x + dx, 0, pos.z + dz);
                if (!c.InBounds(map)) continue;
                var list = c.GetThingList(map);
                for (int i = 0; i < list.Count; i++)
                {
                    if (list[i] is Building_ResonancePlanter)
                        return true;
                }
            }
            return false;
        }
    }

    /// <summary>
    /// 1x1 stone-and-brass resonance planter that boosts nearby Aether flora (+25% growth)
    /// within a 5x5 area (radius 2 in each axis) and slowly nourishes its tile with gentle
    /// Anima-tinted Aether. Accepts any stone blocks without recoloring its brass-rune sprite.
    /// </summary>
    public class Building_ResonancePlanter : Building
    {
        public const int EffectRadius = 2;

        private static readonly Color AreaEdgeColor = new Color(0.70f, 0.86f, 0.92f, 0.65f);
        private static readonly Color PlantHighlightColor = new Color(0.32f, 0.95f, 0.50f, 0.95f);

        public override Color DrawColor => Color.white;

        public override void ExposeData()
        {
            base.ExposeData();
            if (Scribe.mode == LoadSaveMode.PostLoadInit && Stuff == null)
            {
                ThingDef fallback = def?.defaultStuff
                    ?? DefDatabase<ThingDef>.GetNamedSilentFail("BlocksGranite");
                if (fallback != null)
                {
                    SetStuffDirect(fallback);
                }
            }
        }

        public override void TickLong()
        {
            base.TickLong();
            if (!Spawned || Map == null) return;
            var solver = MapComponent_AetherFlow.For(Map)?.Solver;
            if (solver == null || !solver.InBounds(Position.x, Position.z)) return;
            int idx = solver.CellToIndex(Position.x, Position.z);
            if (solver.SampleIndex(idx).Density < 1.15f)
                solver.AddDensityImmediate(idx, 0.04f);
            solver.AddImpurityImmediate(idx, TMAetherImpurityRegistry.SlotAnimaGrace, 0.01f);
        }

        public static List<IntVec3> GetEffectCells(IntVec3 center, Map map)
        {
            var cells = new List<IntVec3>((EffectRadius * 2 + 1) * (EffectRadius * 2 + 1));
            if (map == null) return cells;
            for (int dx = -EffectRadius; dx <= EffectRadius; dx++)
            for (int dz = -EffectRadius; dz <= EffectRadius; dz++)
            {
                IntVec3 c = new IntVec3(center.x + dx, 0, center.z + dz);
                if (c.InBounds(map))
                    cells.Add(c);
            }
            return cells;
        }

        public static List<IntVec3> GetCompatiblePlantCells(IntVec3 center, Map map, out int compatibleCount)
        {
            compatibleCount = 0;
            var cells = new List<IntVec3>();
            if (map == null) return cells;
            for (int dx = -EffectRadius; dx <= EffectRadius; dx++)
            for (int dz = -EffectRadius; dz <= EffectRadius; dz++)
            {
                IntVec3 c = new IntVec3(center.x + dx, 0, center.z + dz);
                if (!c.InBounds(map)) continue;
                var list = c.GetThingList(map);
                bool addedCell = false;
                for (int i = 0; i < list.Count; i++)
                {
                    if (list[i] is Plant_AetherFlora plant && !plant.Destroyed)
                    {
                        compatibleCount++;
                        if (!addedCell)
                        {
                            cells.Add(c);
                            addedCell = true;
                        }
                    }
                }
            }
            return cells;
        }

        public static void DrawResonanceOverlay(IntVec3 center, Map map)
        {
            if (map == null) return;
            var areaCells = GetEffectCells(center, map);
            if (areaCells.Count > 0)
                GenDraw.DrawFieldEdges(areaCells, AreaEdgeColor);

            var plantCells = GetCompatiblePlantCells(center, map, out _);
            if (plantCells.Count > 0)
                GenDraw.DrawFieldEdges(plantCells, PlantHighlightColor);
        }

        public override void DrawExtraSelectionOverlays()
        {
            base.DrawExtraSelectionOverlays();
            if (Spawned && Map != null)
                DrawResonanceOverlay(Position, Map);
        }

        public override string GetInspectString()
        {
            string baseText = base.GetInspectString();
            if (!Spawned || Map == null) return baseText;

            GetCompatiblePlantCells(Position, Map, out int compatibleCount);
            string statusLine = compatibleCount > 0
                ? "TM_AE_ResonancePlanter_ActiveCount".Translate(compatibleCount).ToString()
                : "TM_AE_ResonancePlanter_NoTargets".Translate().ToString();

            var sb = new StringBuilder();
            if (!string.IsNullOrEmpty(baseText))
            {
                sb.AppendLine(baseText);
            }
            sb.Append(statusLine);
            return sb.ToString();
        }
    }

    public class PlaceWorker_ResonancePlanter : PlaceWorker
    {
        private static readonly Color ActiveTextColor = new Color(0.55f, 1f, 0.65f);
        private static readonly Color EmptyTextColor = new Color(0.95f, 0.85f, 0.55f);

        public override void DrawGhost(ThingDef def, IntVec3 center, Rot4 rot, Color ghostCol, Thing thing = null)
        {
            Building_ResonancePlanter.DrawResonanceOverlay(center, Find.CurrentMap);
        }

        public override void DrawPlaceMouseAttachments(float curX, ref float curY, BuildableDef def, IntVec3 center, Rot4 rot)
        {
            Map map = Find.CurrentMap;
            if (map == null) return;

            Building_ResonancePlanter.GetCompatiblePlantCells(center, map, out int compatibleCount);
            string text = compatibleCount > 0
                ? "TM_AE_ResonancePlanter_PlaceCount".Translate(compatibleCount).ToString()
                : "TM_AE_ResonancePlanter_NoTargets".Translate().ToString();

            GameFont prevFont = Text.Font;
            Color prevColor = GUI.color;
            Text.Font = GameFont.Small;
            GUI.color = compatibleCount > 0 ? ActiveTextColor : EmptyTextColor;
            float width = Mathf.Max(220f, Text.CalcSize(text).x + 8f);
            float height = Text.CalcHeight(text, width);
            Widgets.Label(new Rect(curX, curY, width, height), text);
            curY += height + 2f;
            GUI.color = prevColor;
            Text.Font = prevFont;
        }
    }
}
