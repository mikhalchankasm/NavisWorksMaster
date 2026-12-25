using System;
using System.Globalization;
using Autodesk.Navisworks.Api;
using NavisHelper.Agent.Contracts;

namespace NavisHelper.Agent.Services
{
    internal static class GridDisplaySettingsService
    {
        public static GridDisplayState Read(Document document)
        {
            var grids = document.Grids;
            var state = new GridDisplayState { ElevationUnits = document.Units.ToString() };
            if (grids == null) return state;
            state.Mode = grids.RenderMode.ToString();
            var systems = grids.Systems;
            var active = grids.ActiveSystem;
            for (int s = 0; s < systems.Count; s++)
            {
                if (HostRequestDeadline.Current?.ShouldStop == true) throw new OperationCanceledException();
                var system = systems[s];
                var levels = system.Levels;
                var locked = system.LockedLevel;
                var entry = new GridSystemState
                { Id = "system/" + s.ToString(CultureInfo.InvariantCulture), DisplayName = system.DisplayName };
                for (int l = 0; l < levels.Count; l++)
                {
                    if (HostRequestDeadline.Current?.ShouldStop == true) throw new OperationCanceledException();
                    var level = levels[l];
                    var id = entry.Id + "/level/" + l.ToString(CultureInfo.InvariantCulture);
                    entry.Levels.Add(new GridLevelState { Id = id, DisplayName = level.DisplayName, Elevation = level.Elevation });
                    if (Equals(level, locked)) entry.LockedLevelId = id;
                }
                state.Systems.Add(entry);
                if (Equals(system, active))
                {
                    state.ActiveSystemId = entry.Id;
                    state.LockedLevelId = entry.LockedLevelId;
                }
            }
            return state;
        }

        // Called only with a fully resolved plan; all lookups precede the first write.
        public static GridDisplayState Apply(Document document, GridDisplaySettings plan)
        {
            var grids = document.Grids;
            var system = grids.Systems[int.Parse(plan.SystemId.Split('/')[1], CultureInfo.InvariantCulture)];
            var level = plan.LockedLevelId == null ? null :
                system.Levels[int.Parse(plan.LockedLevelId.Split('/')[3], CultureInfo.InvariantCulture)];
            var mode = (GridsRenderMode)Enum.Parse(typeof(GridsRenderMode), plan.Mode);
            if (HostRequestDeadline.Current?.ShouldStop == true) throw new OperationCanceledException();
            if (!Equals(system.LockedLevel, level)) grids.SetSystemLockedLevel(system, level);
            if (!Equals(grids.ActiveSystem, system)) grids.ActiveSystem = system;
            if (grids.RenderMode != mode) grids.RenderMode = mode;
            GridDisplayState after;
            try { after = Read(document); }
            catch (OperationCanceledException exception)
            {
                throw new InvalidOperationException("Grid setters completed but verification was cancelled.", exception);
            }
            if (after.ActiveSystemId != plan.SystemId || after.Mode != plan.Mode || after.LockedLevelId != plan.LockedLevelId)
                throw new InvalidOperationException("Grid display readback differs from the request.");
            return after;
        }
    }
}
