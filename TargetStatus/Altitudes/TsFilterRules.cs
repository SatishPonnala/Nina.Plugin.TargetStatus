using NINA.Astrometry;
using NINA.Core.Utility;
using Nina.Plugin.TargetStatus.NightPlanning;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace Nina.Plugin.TargetStatus.Altitudes {

    /// <summary>
    /// A filter's darkness and moon avoidance, decided by Target Scheduler's own code: its <c>MoonAvoidanceExpert.Evaluate</c>
    /// (TS 5.10 and later; <c>IsRejected</c> in TS 5.9, for NINA 3.2) and <c>TwilightCircumstances.CheckTwilightWithOffset</c>, found by reflection, so a TS update that changes either rule
    /// is followed without a change here. TS's methods take its <c>ITarget</c> and <c>IExposure</c>; they get stand-ins
    /// answering from the database's values (<see cref="TsStandIn"/>), so targets TS won't plan (inactive ones) work too.
    /// Read-only: nothing here changes TS's state. If a call fails, the rest of the night falls back (darkness from the
    /// sun, no moon avoidance) and NINA's log says why.
    /// </summary>
    public sealed class TsFilterRules : IFilterRules {
        private const string Prefix = "TargetStatus: Altitudes:";
        private const string Root = "NINA.Plugin.TargetScheduler.";

        private readonly object expert;
        private readonly MethodInfo evaluate, isRejected;
        private readonly PropertyInfo rejected, separation;
        private readonly MethodInfo adjustTwilight, checkTwilight;
        private readonly Type targetInterface, exposureInterface, twilightLevel;
        private readonly ObserverInfo observer;
        private readonly Dictionary<SkyTarget, object> targets = new();
        private readonly Dictionary<FilterPlan, object> exposures = new();
        private readonly Dictionary<DateTime, object> nights = new();
        private bool moonFailed, twilightFailed;

        public string Source { get; }

        private TsFilterRules(Assembly ts, ObserverSite site) {
            observer = new ObserverInfo { Latitude = site.Latitude, Longitude = site.Longitude, Elevation = site.Elevation };
            var expertType = Type(ts, "Planning.MoonAvoidanceExpert");
            targetInterface = Type(ts, "Planning.Interfaces.ITarget");
            exposureInterface = Type(ts, "Planning.Interfaces.IExposure");
            twilightLevel = Type(ts, "Astrometry.TwilightLevel");
            var twilight = Type(ts, "Astrometry.TwilightCircumstances");

            expert = (expertType.GetConstructor(new[] { typeof(ObserverInfo) }) ?? throw new MissingMemberException("MoonAvoidanceExpert(ObserverInfo)")).Invoke(new object[] { observer });
            var moonArgs = new[] { typeof(DateTime), targetInterface, exposureInterface };
            // TS 5.10 and later: Evaluate, with the separation that was needed. TS 5.9: IsRejected, a yes or no.
            evaluate = expertType.GetMethod("Evaluate", moonArgs);
            if (evaluate != null) {
                rejected = evaluate.ReturnType.GetProperty("Rejected") ?? throw new MissingMemberException("MoonAvoidanceDetermination.Rejected");
                separation = evaluate.ReturnType.GetProperty("AvoidanceSeparation");
            } else {
                isRejected = expertType.GetMethod("IsRejected", moonArgs);
                if (isRejected?.ReturnType != typeof(bool)) { throw new MissingMemberException("MoonAvoidanceExpert.Evaluate or IsRejected"); }
            }
            adjustTwilight = twilight.GetMethod("AdjustTwilightCircumstances", BindingFlags.Public | BindingFlags.Static, new[] { typeof(ObserverInfo), typeof(DateTime) })
                             ?? throw new MissingMemberException("TwilightCircumstances.AdjustTwilightCircumstances");
            checkTwilight = twilight.GetMethods().FirstOrDefault(m => m.Name == "CheckTwilightWithOffset" && m.GetParameters().Length == 3)
                            ?? throw new MissingMemberException("TwilightCircumstances.CheckTwilightWithOffset");
            Source = $"Target Scheduler {ts.GetName().Version}";
        }

        /// <summary>Target Scheduler's rules for a site, or null when TS isn't loaded or doesn't have them (NINA's log says why).</summary>
        /// <param name="ts">TS's assembly; null: the one loaded in NINA.</param>
        public static TsFilterRules TryCreate(ObserverSite site, Assembly ts = null) {
            try {
                // TS's main assembly, not its .Shared or .SyncService; if it lacks what's needed, the constructor says what.
                ts ??= AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "NINA.Plugin.TargetScheduler");
                if (ts == null) {
                    Logger.Info($"{Prefix} Target Scheduler isn't loaded, so moon avoidance isn't shown");
                    return null;
                }
                return new TsFilterRules(ts, site);
            } catch (Exception ex) {
                Logger.Warning($"{Prefix} Target Scheduler's moon avoidance and twilight rules can't be used, so moon avoidance isn't shown: {ex.GetBaseException().Message}");
                return null;
            }
        }

        public bool? DarkEnough(DateTime time, FilterPlan plan) {
            if (twilightFailed) { return null; }
            try {
                // One set of twilight times per night, as TS works them out for a moment in it.
                var key = time.AddHours(-12).Date;
                if (!nights.TryGetValue(key, out var night)) { nights[key] = night = adjustTwilight.Invoke(null, new object[] { observer, time }); }
                return (bool)checkTwilight.Invoke(night, new object[] { time, Enum.ToObject(twilightLevel, (int)plan.Twilight), plan.MinutesOffset });
            } catch (Exception ex) {
                twilightFailed = true;
                Logger.Warning($"{Prefix} Target Scheduler's twilight check failed, so darkness comes from the sun's altitude: {ex.GetBaseException().Message}");
                return null;
            }
        }

        public MoonVerdict Moon(DateTime time, SkyTarget target, FilterPlan plan) {
            if (moonFailed) { return null; }
            try {
                var args = new[] { time, Target(target), Exposure(plan, target) };
                if (evaluate == null) { return new MoonVerdict((bool)isRejected.Invoke(expert, args), null); }
                var verdict = evaluate.Invoke(expert, args);
                return new MoonVerdict((bool)rejected.GetValue(verdict), separation?.GetValue(verdict) as double?);
            } catch (Exception ex) {
                moonFailed = true;
                Logger.Warning($"{Prefix} Target Scheduler's moon avoidance failed, so it isn't shown: {ex.GetBaseException().Message}");
                return null;
            }
        }

        private object Target(SkyTarget t) {
            if (targets.TryGetValue(t, out var proxy)) { return proxy; }
            var coordinates = new Coordinates(Angle.ByHours(t.CatalogRaHours), Angle.ByDegree(t.CatalogDecDegrees), (Epoch)t.EpochCode);
            return targets[t] = TsStandIn.Create(targetInterface, new Dictionary<string, object> {
                ["Name"] = t.Name, ["Coordinates"] = coordinates, ["Epoch"] = (Epoch)t.EpochCode, ["IsPreview"] = true,
            });
        }

        private object Exposure(FilterPlan p, SkyTarget t) {
            if (exposures.TryGetValue(p, out var proxy)) { return proxy; }
            return exposures[p] = TsStandIn.Create(exposureInterface, new Dictionary<string, object> {
                ["FilterName"] = p.FilterName, ["ExposureTemplateName"] = p.TemplateName, ["IsEnabled"] = true, ["PlanTarget"] = Target(t),
                ["TwilightLevel"] = (int)p.Twilight, ["MinutesOffset"] = p.MinutesOffset, ["MoonAvoidanceEnabled"] = p.MoonAvoidance,
                ["MoonAvoidanceSeparation"] = p.MoonSeparation, ["MoonAvoidanceWidth"] = p.MoonWidth, ["MoonRelaxScale"] = p.MoonRelaxScale,
                ["MoonRelaxMaxAltitude"] = p.MoonRelaxMaxAltitude, ["MoonRelaxMinAltitude"] = p.MoonRelaxMinAltitude, ["MoonDownEnabled"] = p.MoonDownEnabled,
            });
        }

        private static Type Type(Assembly ts, string name) => ts.GetType(Root + name, throwOnError: true);
    }

    /// <summary>
    /// Stands in for one of Target Scheduler's interfaces: property reads answer from a set of values (converted to the
    /// property's type), writes are kept, and anything else returns its type's default. Public: the runtime builds the
    /// proxy type in another assembly.
    /// </summary>
    public class TsStandIn : DispatchProxy {
        private Dictionary<string, object> values;

        internal static object Create(Type interfaceType, Dictionary<string, object> values) {
            var proxy = Create(interfaceType, typeof(TsStandIn));
            ((TsStandIn)proxy).values = values;
            return proxy;
        }

        protected override object Invoke(MethodInfo method, object[] args) {
            var type = method.ReturnType;
            if (method.Name.StartsWith("set_", StringComparison.Ordinal) && args?.Length == 1) {
                values[method.Name[4..]] = args[0];
                return null;
            }
            if (method.Name.StartsWith("get_", StringComparison.Ordinal) && values.TryGetValue(method.Name[4..], out var value) && value != null) {
                var target = Nullable.GetUnderlyingType(type) ?? type;
                if (target.IsInstanceOfType(value)) { return value; }
                if (target.IsEnum) { return Enum.ToObject(target, value); }
                return Convert.ChangeType(value, target, System.Globalization.CultureInfo.InvariantCulture);
            }
            return type == typeof(void) || !type.IsValueType ? null : Activator.CreateInstance(type);
        }
    }
}
