using System;
using HarmonyLib;
using UnicornsCustomSeeds.TemplateUtils;
using UnityEngine;

#if IL2CPP
using Il2CppScheduleOne.ObjectScripts;
using Il2CppScheduleOne.PlayerTasks;
#elif MONO
using ScheduleOne.ObjectScripts;
using ScheduleOne.PlayerTasks;
#endif

namespace UnicornsCustomSeeds.Patches
{
    /// <summary>
    /// Keeps the spawn chunks of the apply-spawn-to-bed task inside the bed. Vanilla bug, not
    /// specific to custom spawn.
    ///
    /// SpawnChunk.Break launches each child chunk with up to ~1.6 m/s of random velocity from
    /// the pourable start point, only 0.26 m above a 0.92 m soil square
    /// (MushroomBed._internalSideLength). Chunks regularly clear the bed's low walls, land
    /// where the task's click detection can't reach them, or pass through a wall and fall out
    /// of the world, which leaves the task unfinishable.
    ///
    /// Each frame of the task, any loose chunk outside the soil square is put back just inside
    /// it (in SoilContainer space, so a rotated bed works), with its outward velocity turned
    /// into a soft bounce. A chunk below the soil surface is lifted back onto it.
    /// </summary>
    [HarmonyPatch(typeof(ApplyShroomSpawnTask), nameof(ApplyShroomSpawnTask.Update))]
    public static class ShroomSpawnChunkContainmentPatch
    {
        // Keeps chunks clear of the inner wall faces.
        private const float WallMargin = 0.04f;
        // Height above the soil surface a sunk chunk is put back at.
        private const float SurfaceLift = 0.02f;
        // Fraction of outward speed kept, reversed, when a chunk is pushed back in.
        private const float Bounce = 0.3f;

        public static void Postfix(ApplyShroomSpawnTask __instance)
        {
            try
            {
                MushroomBed bed = __instance._mushroomBed;
                SpawnChunk baseChunk = __instance._baseSpawnChunk;
                if (bed == null || baseChunk == null) return;

                Transform soil = bed.SoilContainer;
                if (soil == null) return;

                float half = bed.GetGrowSurfaceSideLength() * 0.5f - WallMargin;
                if (half <= 0f) return;

                foreach (SpawnChunk chunk in baseChunk.GetComponentsInChildren<SpawnChunk>(false))
                    Contain(chunk, soil, half);
            }
            catch (Exception e)
            {
                Utility.PrintException(e, "ShroomSpawnChunkContainmentPatch.Postfix");
            }
        }

        private static void Contain(SpawnChunk chunk, Transform soil, float half)
        {
            Rigidbody rb = chunk.GetComponent<Rigidbody>();
            Collider col = chunk.GetComponent<Collider>();
            // Kinematic = not broken off yet; collider off = already mixed into the soil.
            if (rb == null || rb.isKinematic || col == null || !col.enabled) return;

            Vector3 local = soil.InverseTransformPoint(rb.position);
            Vector3 vel = soil.InverseTransformDirection(rb.velocity);
            bool moved = false;

            if (local.x > half) { local.x = half; if (vel.x > 0f) vel.x = -vel.x * Bounce; moved = true; }
            else if (local.x < -half) { local.x = -half; if (vel.x < 0f) vel.x = -vel.x * Bounce; moved = true; }

            if (local.z > half) { local.z = half; if (vel.z > 0f) vel.z = -vel.z * Bounce; moved = true; }
            else if (local.z < -half) { local.z = -half; if (vel.z < 0f) vel.z = -vel.z * Bounce; moved = true; }

            // SoilContainer's origin sits on the soil surface (it moves with the soil level).
            if (local.y < 0f) { local.y = SurfaceLift; if (vel.y < 0f) vel.y = 0f; moved = true; }

            if (!moved) return;

            Vector3 world = soil.TransformPoint(local);
            rb.position = world;
            chunk.transform.position = world;
            rb.velocity = soil.TransformDirection(vel);
        }
    }
}
