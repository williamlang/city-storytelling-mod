using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using CityStoryMod.Snapshot;
using CityStoryMod.Storyteller;
using Colossal.Logging;
using Colossal.PSI.Environment;
using Game;
using Game.Areas;
using Game.Buildings;
using Game.Citizens;
using Game.City;
using Game.Common;
using Game.Companies;
using Game.Modding;
using Game.Prefabs;
using Game.SceneFlow;
using Game.Simulation;
using Game.Tools;
using Game.UI;
using Newtonsoft.Json;
using Unity.Collections;
using Unity.Entities;
using UnityEngine;

namespace CityStoryMod.Systems.Collectors
{
    static class LoadedModsCollector
    {
        // v0.11 (#39) — the code mods CS2 reports as enabled this session, so
        // the storyteller can check `snapshot.mods.loaded` against the shipped
        // `mod-effects.md` registry and adjust its grounding (a peer mod can
        // bend population scale, citizen aging, services, or add whole systems
        // like elections that the vanilla-calibrated grounding rules don't know
        // about). Id is the assembly name (the registry's match key); the same
        // reflective-light modManager walk CartoBridge uses. Asset-only mods
        // (props/buildings — no gameplay-mechanic effect) carry no assembly and
        // are skipped: the registry is about mechanics, not content.
        public static object Collect()
        {
            var modManager = GameManager.instance?.modManager;
            if (modManager == null) return new object[0];

            var found = new List<(string id, string version)>();
            var seen = new HashSet<string>();
            foreach (ModManager.ModInfo mod in modManager)
            {
                Assembly asm = null;
                try { asm = mod.asset?.assembly; }
                catch { /* asset not loaded / disabled — skip */ }
                if (asm == null) continue;

                var asmName = asm.GetName();
                string id = asmName.Name;
                if (string.IsNullOrEmpty(id) || !seen.Add(id)) continue;
                found.Add((id, asmName.Version?.ToString()));
            }

            found.Sort((a, b) => string.CompareOrdinal(a.id, b.id));
            return found
                .Select(m => (object)new { id = m.id, name = m.id, version = m.version })
                .ToList();
        }
    }
}
