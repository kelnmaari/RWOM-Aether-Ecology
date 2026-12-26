using System;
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

            if (mult > 1f && Growth < 1f && def.plant.growDays > 0f)
            {
                float baseDelta = 2000f / (def.plant.growDays * 60000f);
                Growth = Mathf.Clamp01(Growth + baseDelta * (mult - 1f));
            }

            if (FloraExt.purifiesNecrotic && Growth > 0.35f)
            {
                solver.ConsumeImpurityImmediate(idx, TMAetherImpurityRegistry.SlotNecrotic, 0.015f);
                solver.AddImpurityImmediate(idx, TMAetherImpurityRegistry.SlotAnimaGrace, 0.012f);
            }

            if (FloraExt.wildSparkChance > 0f && s.Impurity1 > 0.45f && Rand.Chance(FloraExt.wildSparkChance))
            {
                FleckMaker.ThrowMicroSparks(Position.ToVector3Shifted(), Map);
                solver.AddDensityImmediate(idx, 0.08f);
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
            int rad = 2;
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
    /// and slowly nourishes its tile with gentle Anima-tinted Aether.
    /// </summary>
    public class Building_ResonancePlanter : Building
    {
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
    }
}
