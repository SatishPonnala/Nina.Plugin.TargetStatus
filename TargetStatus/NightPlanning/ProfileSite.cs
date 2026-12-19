using NINA.Profile.Interfaces;
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace Nina.Plugin.TargetStatus.NightPlanning {

    /// <summary>Reads an observing site from a NINA profile.</summary>
    internal static class ProfileSite {
        public static ObserverSite Of(IProfile profile) =>
            profile?.AstrometrySettings is { } a ? new ObserverSite(a.Latitude, a.Longitude, a.Elevation) : null;

        /// <summary>
        /// From a profile file. NINA only loads the active profile; loading another through NINA would lock its file, so the
        /// three values are read straight from the XML.
        /// </summary>
        public static ObserverSite FromFile(string path) {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var settings = XDocument.Load(stream).Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "AstrometrySettings")
                ?? throw new InvalidDataException("no AstrometrySettings");
            double Value(string name) => double.Parse(
                settings.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value ?? "0", CultureInfo.InvariantCulture);
            return new ObserverSite(Value("Latitude"), Value("Longitude"), Value("Elevation"));
        }
    }
}
