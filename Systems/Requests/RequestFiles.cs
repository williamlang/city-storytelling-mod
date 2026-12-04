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
using CityStoryMod.Systems.Collectors;

namespace CityStoryMod.Systems.Requests
{
    // File handling shared by the request channels. A request file is always
    // consumed — deleted once processed, or set aside if it couldn't be
    // parsed — so a bad file isn't re-read on every heartbeat.
    static class RequestFiles
    {
        public static void TryDeleteFile(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        public static void TrySetAside(string path, string cityDir, string destFileName)
        {
            try
            {
                string dest = Path.Combine(cityDir, destFileName);
                if (File.Exists(dest)) File.Delete(dest);
                File.Move(path, dest);
            }
            catch { }
        }
    }
}
