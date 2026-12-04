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
    // snapshot.map — the world the city sits inside: map name, theme, and the
    // climate fields that give the storyteller a real geography to anchor
    // canon to.
    sealed class MapMetadataReader
    {
        static readonly ILog _log = Mod.Log;

        // Game.UI.MapMetadataSystem — held reflectively so we don't pull in
        // Game.UI as a compile-time reference for one type. Resolved lazily
        // on first export. The [diag] dump on first run surfaced these
        // additional fields beyond the original mapName.
        object _mapMetadataSystem;
        PropertyInfo _p_mapName;
        PropertyInfo _p_mapTheme;
        PropertyInfo _p_mapLatitude;
        PropertyInfo _p_mapLongitude;
        PropertyInfo _p_mapCloudiness;
        PropertyInfo _p_mapPrecipitation;
        PropertyInfo _p_mapGroundWater;
        PropertyInfo _p_mapSurfaceWater;
        PropertyInfo _p_mapTemperatureRange;     // returns Bounds1 { float min, max }
        bool _mapMetadataLogged;

        // MapMetadataSystem lives in Game.UI; resolve reflectively from
        // NameSystem's assembly (also Game.UI, already referenced) to
        // avoid pulling more of Game.UI as a compile reference. Carto
        // accesses the same system via the standard ECS GetOrCreate
        // pattern (see Carto's Instance.cs:61). Failure is non-fatal —
        // map.* fields stay null and a warning lands in the log.
        public MapMetadataReader(World world)
        {
            try
            {
                Type mapMetaType = typeof(NameSystem).Assembly.GetType("Game.UI.MapMetadataSystem");
                if (mapMetaType != null)
                {
                    var getOrCreate = typeof(World).GetMethod("GetOrCreateSystemManaged", Type.EmptyTypes);
                    if (getOrCreate != null)
                    {
                        _mapMetadataSystem = getOrCreate.MakeGenericMethod(mapMetaType).Invoke(world, null);
                        const BindingFlags pf = BindingFlags.Public | BindingFlags.Instance;
                        _p_mapName             = mapMetaType.GetProperty("mapName", pf);
                        _p_mapTheme            = mapMetaType.GetProperty("theme", pf);
                        _p_mapLatitude         = mapMetaType.GetProperty("latitude", pf);
                        _p_mapLongitude        = mapMetaType.GetProperty("longitude", pf);
                        _p_mapCloudiness       = mapMetaType.GetProperty("cloudiness", pf);
                        _p_mapPrecipitation    = mapMetaType.GetProperty("precipitation", pf);
                        _p_mapGroundWater      = mapMetaType.GetProperty("groundWaterAvailability", pf);
                        _p_mapSurfaceWater     = mapMetaType.GetProperty("surfaceWaterAvailability", pf);
                        _p_mapTemperatureRange = mapMetaType.GetProperty("temperatureRange", pf);
                    }
                }
                if (_mapMetadataSystem == null || _p_mapName == null)
                    _log.Warn("MapMetadataSystem or mapName property not found; map.name will stay null.");
            }
            catch (Exception ex)
            {
                _log.Warn($"MapMetadataSystem resolution failed: {ex.Message}; map.* will stay null.");
            }
        }

        // Each property is read on its own so a single bad one doesn't drop
        // the whole block.
        public object Read()
        {
            ReadMapBounds1(_p_mapTemperatureRange, out float? temperatureMin, out float? temperatureMax);
            return new
            {
                name = ReadMapString(_p_mapName),
                theme = ReadMapString(_p_mapTheme),
                latitude = ReadMapFloat(_p_mapLatitude),
                longitude = ReadMapFloat(_p_mapLongitude),
                temperature_min_c = temperatureMin,
                temperature_max_c = temperatureMax,
                cloudiness = ReadMapFloat(_p_mapCloudiness),
                precipitation = ReadMapFloat(_p_mapPrecipitation),
                ground_water_availability = ReadMapFloat(_p_mapGroundWater),
                surface_water_availability = ReadMapFloat(_p_mapSurfaceWater),
            };
        }

        public void LogOnce()
        {
            if (_mapMetadataLogged) return;
            _mapMetadataLogged = true;
            LogMapMetadataOnce();
        }

        // Pull a string-typed MapMetadataSystem property. Returns null on
        // missing property, missing system, exception, or empty/whitespace.
        string ReadMapString(PropertyInfo p)
        {
            if (_mapMetadataSystem == null || p == null) return null;
            try
            {
                string v = (string)p.GetValue(_mapMetadataSystem);
                return string.IsNullOrWhiteSpace(v) ? null : v;
            }
            catch (Exception ex)
            {
                _log.Warn($"Reading map.{p.Name} failed: {ex.Message}");
                return null;
            }
        }

        // Pull a float-typed MapMetadataSystem property.
        float? ReadMapFloat(PropertyInfo p)
        {
            if (_mapMetadataSystem == null || p == null) return null;
            try { return Convert.ToSingle(p.GetValue(_mapMetadataSystem)); }
            catch (Exception ex)
            {
                _log.Warn($"Reading map.{p.Name} failed: {ex.Message}");
                return null;
            }
        }

        // Pull min/max out of a Colossal.Mathematics.Bounds1 value-typed
        // property. Read reflectively to avoid the Colossal.Mathematics
        // compile-time dependency — same pattern as the rest of this file.
        void ReadMapBounds1(PropertyInfo p, out float? min, out float? max)
        {
            min = null; max = null;
            if (_mapMetadataSystem == null || p == null) return;
            try
            {
                object bounds = p.GetValue(_mapMetadataSystem);
                if (bounds == null) return;
                Type t = bounds.GetType();
                var fMin = t.GetField("min") ?? t.GetField("Min") ?? t.GetField("m_Min");
                var fMax = t.GetField("max") ?? t.GetField("Max") ?? t.GetField("m_Max");
                if (fMin != null) min = Convert.ToSingle(fMin.GetValue(bounds));
                if (fMax != null) max = Convert.ToSingle(fMax.GetValue(bounds));
            }
            catch (Exception ex)
            {
                _log.Warn($"Reading map.{p.Name} bounds failed: {ex.Message}");
            }
        }

        // One-time dump of MapMetadataSystem's full property surface. We only
        // wire `mapName` into the snapshot now; this log surfaces everything
        // else the system exposes (theme, size, climate, image, etc.) so
        // future cycles can add fields by name without re-spelunking.
        void LogMapMetadataOnce()
        {
            if (_mapMetadataSystem == null)
            {
                _log.Info("[diag] MapMetadataSystem: not resolved; map.* will stay null.");
                return;
            }
            try
            {
                Type t = _mapMetadataSystem.GetType();
                var props = t.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                    .Where(p => p.GetIndexParameters().Length == 0)
                    .OrderBy(p => p.Name)
                    .Select(p =>
                    {
                        object value;
                        try { value = p.GetValue(_mapMetadataSystem); }
                        catch (Exception ex) { value = $"<error: {ex.GetType().Name}>"; }
                        // Truncate big strings / collection ToStrings to keep the log readable.
                        string display = value?.ToString() ?? "null";
                        if (display.Length > 120) display = display.Substring(0, 117) + "...";
                        return $"{p.Name}:{p.PropertyType.Name}={display}";
                    })
                    .ToArray();
                _log.Info($"[diag] {t.FullName} properties: {string.Join(", ", props)}");
            }
            catch (Exception ex)
            {
                _log.Warn($"[diag] LogMapMetadataOnce failed: {ex.Message}");
            }
        }
    }
}
