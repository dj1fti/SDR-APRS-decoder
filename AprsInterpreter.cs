using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace SDRSharp.APRS
{
    public static class AprsInterpreter
    {
        private static readonly List<ToCallEntry> ToCallEntries = LoadToCallEntries();
        private static readonly List<MicEDeviceEntry> MicEDeviceEntries = LoadMicEDeviceEntries();
        private static readonly Dictionary<string, string> SymbolOverlayEntries = LoadSymbolOverlayEntries();
        private static readonly Dictionary<string, TelemetryMetadata> TelemetryMetadataByStation = new Dictionary<string, TelemetryMetadata>(StringComparer.OrdinalIgnoreCase);
        private static readonly object TelemetryMetadataLock = new object();

        public static string Interpret(string packet)
        {
            return Interpret(packet, 0);
        }

        private static string Interpret(string packet, int encapsulationDepth)
        {
            var separator = packet.IndexOf(':');
            if (separator < 0)
            {
                return packet + "\r\nAX.25 Source Address: Unknown\r\nAX.25 Destination Address: Unknown\r\nInformation: Unrecognized packet format.";
            }

            var header = packet.Substring(0, separator);
            var information = packet.Substring(separator + 1);
            var sourceEnd = header.IndexOf('>');
            var sourceCallsign = sourceEnd > 0 ? header.Substring(0, sourceEnd) : "Unknown";
            var source = sourceEnd > 0 ? TranslateAddress(sourceCallsign) : "Unknown";
            var destinationAndPath = sourceEnd >= 0 ? header.Substring(sourceEnd + 1) : "Unknown";
            var pathStart = destinationAndPath.IndexOf(',');
            var destinationAddress = pathStart >= 0 ? destinationAndPath.Substring(0, pathStart) : destinationAndPath;
            var isMicE = information.Length > 0 && (information[0] == '\'' || information[0] == '`');
            var destinationInterpretation = DescribeDestinationAddress(destinationAddress, isMicE);
            var path = pathStart >= 0 ? destinationAndPath.Substring(pathStart + 1) : "";
            UpdateTelemetryMetadata(information);

            var result = new StringBuilder();
            result.AppendLine(SanitizePacket(packet));
            result.Append("AX.25 Source Address: ");
            result.AppendLine(source);
            if (destinationInterpretation.Length > 0)
            {
                result.Append("AX.25 Destination Address: ");
                result.AppendLine(destinationInterpretation);
            }
            if (path.Length > 0)
            {
                result.Append("AX.25 Digipeater Addresses: ");
                result.AppendLine(path);
            }
            if (isMicE)
            {
                AppendMicEFields(result, destinationAddress, information);
            }
            else if (information.Length > 0 && information[0] == '}')
            {
                AppendThirdPartyFields(result, information, encapsulationDepth);
            }
            else
            {
                AppendInformationFields(result, information, sourceCallsign);
            }
            return result.ToString().TrimEnd('\r', '\n');
        }

        private static string SanitizePacket(string packet)
        {
            var result = new StringBuilder(packet.Length);
            foreach (var character in packet)
            {
                result.Append(character < 32 || character == 127 ? '.' : character);
            }
            return result.ToString();
        }

        private static void AppendMicEFields(StringBuilder result, string destination, string information)
        {
            result.AppendLine("APRS Data Type Identifier: Mic-E Position Report");
            var ssidSeparator = destination.IndexOf('-');
            if (ssidSeparator >= 0)
            {
                destination = destination.Substring(0, ssidSeparator);
            }
            if (destination.Length < 6 || information.Length < 8)
            {
                result.Append("Information: Incomplete Mic-E position data.");
                return;
            }

            var destinationDigits = new int[6];
            var standardStatus = 0;
            var customStatus = 0;
            for (var i = 0; i < destinationDigits.Length; i++)
            {
                var character = char.ToUpperInvariant(destination[i]);
                var statusMask = i < 3 ? 1 << (2 - i) : 0;
                if (character >= '0' && character <= '9')
                {
                    destinationDigits[i] = character - '0';
                }
                else if (character >= 'A' && character <= 'J')
                {
                    destinationDigits[i] = character - 'A';
                    customStatus |= statusMask;
                }
                else if (character >= 'P' && character <= 'Y')
                {
                    destinationDigits[i] = character - 'P';
                    standardStatus |= statusMask;
                }
                else if (character == 'K')
                {
                    customStatus |= statusMask;
                }
                else if (character == 'Z')
                {
                    standardStatus |= statusMask;
                }
                else if (character != 'L')
                {
                    result.Append("Information: Invalid Mic-E destination encoding.");
                    return;
                }
            }

            var latitudeDegrees = destinationDigits[0] * 10 + destinationDigits[1];
            var latitudeMinutes = destinationDigits[2] * 10 + destinationDigits[3] + destinationDigits[4] / 10.0 + destinationDigits[5] / 100.0;
            var latitudeNorth = destination[3] >= 'P' && destination[3] <= 'Z';
            if (!latitudeNorth && destination[3] != 'L' && !(destination[3] >= '0' && destination[3] <= '9'))
            {
                result.Append("Information: Invalid Mic-E latitude hemisphere.");
                return;
            }
            if (latitudeDegrees > 90 || latitudeMinutes >= 60 || (latitudeDegrees == 90 && latitudeMinutes > 0))
            {
                result.Append("Information: Invalid Mic-E latitude.");
                return;
            }

            var longitudeOffset = destination[4] >= 'P' && destination[4] <= 'Z' ? 100 : 0;
            if (longitudeOffset == 0 && destination[4] != 'L' && !(destination[4] >= '0' && destination[4] <= '9'))
            {
                result.Append("Information: Invalid Mic-E longitude offset.");
                return;
            }
            var west = destination[5] >= 'P' && destination[5] <= 'Z';
            if (!west && destination[5] != 'L' && !(destination[5] >= '0' && destination[5] <= '9'))
            {
                result.Append("Information: Invalid Mic-E longitude hemisphere.");
                return;
            }

            var longitudeDegreeCode = information[1];
            var longitudeDegrees = -1;
            if (longitudeOffset == 0 && longitudeDegreeCode >= 38 && longitudeDegreeCode <= 127)
            {
                longitudeDegrees = longitudeDegreeCode - 28;
            }
            else if (longitudeOffset != 0 && longitudeDegreeCode >= 118 && longitudeDegreeCode <= 127)
            {
                longitudeDegrees = longitudeDegreeCode - 118;
            }
            else if (longitudeOffset != 0 && longitudeDegreeCode >= 108 && longitudeDegreeCode <= 117)
            {
                longitudeDegrees = longitudeDegreeCode - 8;
            }
            else if (longitudeOffset != 0 && longitudeDegreeCode >= 38 && longitudeDegreeCode <= 107)
            {
                longitudeDegrees = longitudeDegreeCode + 72;
            }

            var longitudeMinuteCode = information[2];
            var longitudeMinutes = longitudeMinuteCode >= 88 && longitudeMinuteCode <= 97
                ? longitudeMinuteCode - 88
                : longitudeMinuteCode >= 38 && longitudeMinuteCode <= 87 ? longitudeMinuteCode - 28 : -1;
            var longitudeHundredthsCode = information[3];
            var longitudeHundredths = longitudeHundredthsCode >= 28 && longitudeHundredthsCode <= 127
                ? longitudeHundredthsCode - 28
                : -1;
            if (longitudeDegrees < 0 || longitudeDegrees > 179 || longitudeMinutes < 0 || longitudeHundredths < 0)
            {
                result.Append("Information: Invalid Mic-E longitude.");
                return;
            }

            result.Append("Latitude: ");
            result.AppendLine(FormatAprsCoordinate(latitudeDegrees, latitudeMinutes, latitudeNorth ? 'N' : 'S', true));
            result.Append("Longitude: ");
            result.AppendLine(FormatAprsCoordinate(longitudeDegrees, longitudeMinutes + longitudeHundredths / 100.0, west ? 'W' : 'E', false));
            result.Append("Symbol: ");
            result.AppendLine(DescribeMicESymbol(information[7], information.Length > 8 && IsMicESymbolTable(information[8]) ? information[8] : '/'));
            result.Append("Status: ");
            result.AppendLine(DescribeMicEStatus(standardStatus, customStatus));

            var speedFirst = information[4] - 28;
            var speedSecond = information[5] - 28;
            var courseThird = information[6] - 28;
            if (speedFirst < 0 || speedSecond < 0 || courseThird < 0)
            {
                result.AppendLine("Speed: Unknown");
                result.AppendLine("Course: Unknown");
            }
            else
            {
                var speedKnots = speedFirst * 10 + speedSecond / 10;
                if (speedKnots >= 800)
                {
                    speedKnots -= 800;
                }
                var course = (speedSecond % 10) * 100 + courseThird;
                if (course >= 400)
                {
                    course -= 400;
                }
                if (course > 360)
                {
                    result.AppendLine("Speed: Unknown");
                    result.AppendLine("Course: Unknown");
                }
                else
                {
                    result.AppendLine("Speed: " + FormatSpeedKmh(speedKnots));
                    result.AppendLine(course == 0 ? "Course: Unknown" : "Course: " + (course == 360 ? 0 : course).ToString(CultureInfo.InvariantCulture) + " degrees");
                }
            }

            var commentOffset = information.Length > 8 && IsMicESymbolTable(information[8]) ? 9 : 8;
            var deviceType = '\0';
            if (commentOffset < information.Length && (information[commentOffset] == '>' || information[commentOffset] == ']'))
            {
                deviceType = information[commentOffset++];
            }
            var comment = information.Substring(commentOffset);
            var altitudeMeters = 0;
            var hasAltitude = false;
            var altitudeOffset = comment.Length >= 5 && comment[0] == '`' && IsMicEAltitude(comment, 1) ? 1 : 0;
            if (IsMicEAltitude(comment, altitudeOffset))
            {
                altitudeMeters = (comment[altitudeOffset] - 33) * 91 * 91 + (comment[altitudeOffset + 1] - 33) * 91 + comment[altitudeOffset + 2] - 33 - 10000;
                comment = comment.Substring(altitudeOffset + 4);
                hasAltitude = true;
            }

            var device = IdentifyMicEDevice(information[0], deviceType, ref comment);
            result.Append("Mic-E Device: ");
            result.AppendLine(device);
            if (hasAltitude)
            {
                var altitudeFeet = (int)Math.Round(altitudeMeters * 3.28084, MidpointRounding.AwayFromZero);
                result.Append("Altitude: ");
                result.AppendLine(altitudeFeet.ToString(CultureInfo.InvariantCulture) + " ft (" + altitudeMeters.ToString(CultureInfo.InvariantCulture) + " m)");
            }
            AppendCommentFields(result, comment, information[7]);
        }

        private static bool IsMicESymbolTable(char character)
        {
            return character == '/' || character == '\\' || (character >= 'A' && character <= 'Z') || (character >= '0' && character <= '9');
        }

        private static bool IsBase91(char character)
        {
            return character >= '!' && character <= '{';
        }

        private static bool IsMicEAltitude(string comment, int offset)
        {
            return comment.Length >= offset + 4 && comment[offset + 3] == '}' &&
                IsBase91(comment[offset]) && IsBase91(comment[offset + 1]) && IsBase91(comment[offset + 2]);
        }

        private static string FormatSpeedKmh(int speedKnots)
        {
            var speedKmh = (int)Math.Round(speedKnots * 1.852, MidpointRounding.AwayFromZero);
            return speedKnots.ToString(CultureInfo.InvariantCulture) + " knots (" + speedKmh.ToString(CultureInfo.InvariantCulture) + " km/h)";
        }

        private static string DescribeMicEStatus(int standardStatus, int customStatus)
        {
            string[] standardStatuses = { "Emergency", "Priority", "Special", "Committed", "Returning", "In Service", "En Route", "Off Duty" };
            string[] customStatuses = { "Emergency", "Custom-6", "Custom-5", "Custom-4", "Custom-3", "Custom-2", "Custom-1", "Custom-0" };
            if (standardStatus == 0 && customStatus == 0)
            {
                return standardStatuses[0];
            }
            if (standardStatus == 0)
            {
                return customStatuses[customStatus];
            }
            if (customStatus == 0)
            {
                return standardStatuses[standardStatus];
            }
            return "Unknown Mic-E status";
        }

        private static string IdentifyMicEDevice(char dataType, char deviceType, ref string comment)
        {
            MicEDeviceEntry bestMatch = null;
            var bestSpecificity = -1;
            var bestSuffixStart = -1;
            foreach (var entry in MicEDeviceEntries)
            {
                if (entry.Prefix.Length > 0 && entry.Prefix[0] != deviceType)
                {
                    continue;
                }
                if (entry.Prefix.Length == 0 && dataType != '`')
                {
                    continue;
                }

                var suffixStart = entry.Suffix.Length > 0 ? FindMicEDeviceSuffix(comment, entry.Suffix) : -1;
                if (entry.Suffix.Length > 0 && suffixStart < 0)
                {
                    continue;
                }

                var specificity = entry.Prefix.Length + entry.Suffix.Length;
                if (specificity > bestSpecificity)
                {
                    bestMatch = entry;
                    bestSpecificity = specificity;
                    bestSuffixStart = suffixStart;
                }
            }

            if (bestMatch != null)
            {
                if (bestMatch.Suffix.Length > 0)
                {
                    comment = comment.Substring(0, bestSuffixStart) + comment.Substring(bestSuffixStart + bestMatch.Suffix.Length);
                }
                return FormatMicEDeviceName(bestMatch.Model, bestMatch.Vendor);
            }

            if (deviceType == '>') return "Kenwood TH-D7";
            if (deviceType == ']') return "Kenwood TM-D700";
            return "Unknown";
        }

        private static int FindMicEDeviceSuffix(string comment, string suffix)
        {
            var contentEnd = comment.Length;
            while (contentEnd > 0 && (comment[contentEnd - 1] == '.' || comment[contentEnd - 1] == ',' || comment[contentEnd - 1] == '!' || comment[contentEnd - 1] == '?'))
            {
                contentEnd--;
            }

            if (contentEnd < suffix.Length || !comment.Substring(0, contentEnd).EndsWith(suffix, StringComparison.Ordinal))
            {
                return -1;
            }
            return contentEnd - suffix.Length;
        }

        private static string FormatMicEDeviceName(string model, string vendor)
        {
            if (string.IsNullOrWhiteSpace(model)) return vendor;
            if (string.IsNullOrWhiteSpace(vendor)) return model;
            return vendor + " " + model;
        }

        private static string TranslateAddress(string address)
        {
            var ssidSeparator = address.LastIndexOf('-');
            int ssid;
            if (ssidSeparator < 0 || !int.TryParse(address.Substring(ssidSeparator + 1), NumberStyles.None, CultureInfo.InvariantCulture, out ssid))
            {
                return address;
            }

            string meaning;
            switch (ssid)
            {
                case 0: meaning = "Primary station"; break;
                case 1:
                case 2:
                case 3:
                case 4:
                case 15: meaning = "Additional station"; break;
                case 5: meaning = "Other network"; break;
                case 6: meaning = "Special activity"; break;
                case 7: meaning = "Handheld station"; break;
                case 8: meaning = "Boat, RV, or camping station"; break;
                case 9: meaning = "Mobile station"; break;
                case 10: meaning = "Internet gateway"; break;
                case 11: meaning = "Balloon, aircraft, or spacecraft"; break;
                case 12: meaning = "APRStt, DTMF, or RFID station"; break;
                case 13: meaning = "Weather station"; break;
                case 14: meaning = "Truck or full-time driver"; break;
                default: return address;
            }

            return address.Substring(0, ssidSeparator) + " (" + meaning + ")";
        }

        private static string DescribeDestinationAddress(string address, bool isMicE)
        {
            if (isMicE)
            {
                return "";
            }

            var translated = TranslateDestination(address);
            if (!string.Equals(translated, address, StringComparison.OrdinalIgnoreCase))
            {
                return translated;
            }

            return "";
        }

        private static string TranslateDestination(string address)
        {
            ToCallEntry bestMatch = null;
            var bestSpecificity = -1;
            foreach (var entry in ToCallEntries)
            {
                if (!MatchesToCall(entry.ToCall, address))
                {
                    continue;
                }

                var specificity = GetToCallSpecificity(entry.ToCall);
                if (specificity > bestSpecificity)
                {
                    bestMatch = entry;
                    bestSpecificity = specificity;
                }
            }

            if (bestMatch == null)
            {
                return address;
            }

            var details = new StringBuilder();
            if (!string.IsNullOrWhiteSpace(bestMatch.Model) && !string.Equals(bestMatch.Model, "Unknown", StringComparison.OrdinalIgnoreCase))
            {
                details.Append(bestMatch.Model);
            }
            if (!string.IsNullOrWhiteSpace(bestMatch.Vendor) && !string.Equals(bestMatch.Vendor, "Unknown", StringComparison.OrdinalIgnoreCase))
            {
                if (details.Length > 0)
                {
                    details.Append(" - ");
                }
                details.Append(bestMatch.Vendor);
            }

            return details.Length == 0 ? address : details.ToString();
        }

        private static bool MatchesToCall(string pattern, string address)
        {
            var addressIndex = 0;
            for (var patternIndex = 0; patternIndex < pattern.Length; patternIndex++)
            {
                var patternCharacter = pattern[patternIndex];
                if (patternCharacter == '*')
                {
                    return patternIndex == pattern.Length - 1;
                }
                if (addressIndex >= address.Length)
                {
                    return false;
                }
                if (patternCharacter == '?')
                {
                    addressIndex++;
                }
                else if (patternCharacter == 'n')
                {
                    if (!char.IsDigit(address[addressIndex]))
                    {
                        return false;
                    }
                    addressIndex++;
                }
                else if (char.ToUpperInvariant(patternCharacter) != char.ToUpperInvariant(address[addressIndex]))
                {
                    return false;
                }
                else
                {
                    addressIndex++;
                }
            }

            return addressIndex == address.Length;
        }

        private static int GetToCallSpecificity(string pattern)
        {
            var specificity = 0;
            foreach (var character in pattern)
            {
                if (character != '?' && character != '*' && character != 'n')
                {
                    specificity++;
                }
            }
            return specificity;
        }

        private static List<MicEDeviceEntry> LoadMicEDeviceEntries()
        {
            var entries = new List<MicEDeviceEntry>();
            using (var stream = typeof(AprsInterpreter).Assembly.GetManifestResourceStream("SDRSharp.APRS.tocalls.yaml"))
            {
                if (stream == null)
                {
                    throw new InvalidOperationException("The embedded Mic-E device catalog is missing.");
                }

                using (var reader = new StreamReader(stream))
                {
                    var section = "";
                    MicEDeviceEntry current = null;
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        var trimmed = line.Trim();
                        if (trimmed == "mice:" || trimmed == "micelegacy:" || trimmed == "tocalls:")
                        {
                            if (current != null) entries.Add(current);
                            current = null;
                            section = trimmed.Substring(0, trimmed.Length - 1);
                            if (section == "tocalls") break;
                            continue;
                        }

                        var key = section == "micelegacy" ? "- prefix:" : "- suffix:";
                        if ((section == "mice" || section == "micelegacy") && trimmed.StartsWith(key, StringComparison.Ordinal))
                        {
                            if (current != null) entries.Add(current);
                            current = new MicEDeviceEntry();
                            var value = ParseCatalogValue(trimmed.Substring(key.Length));
                            if (section == "micelegacy") current.Prefix = value;
                            else current.Suffix = value;
                        }
                        else if (current != null && trimmed.StartsWith("suffix:", StringComparison.Ordinal))
                        {
                            current.Suffix = ParseCatalogValue(trimmed.Substring("suffix:".Length));
                        }
                        else if (current != null && trimmed.StartsWith("model:", StringComparison.Ordinal))
                        {
                            current.Model = ParseCatalogValue(trimmed.Substring("model:".Length));
                        }
                        else if (current != null && trimmed.StartsWith("vendor:", StringComparison.Ordinal))
                        {
                            current.Vendor = ParseCatalogValue(trimmed.Substring("vendor:".Length));
                        }
                    }
                    if (current != null) entries.Add(current);
                }
            }
            return entries;
        }

        private static List<ToCallEntry> LoadToCallEntries()
        {
            var entries = new List<ToCallEntry>();
            var assembly = typeof(AprsInterpreter).Assembly;
            using (var stream = assembly.GetManifestResourceStream("SDRSharp.APRS.tocalls.yaml"))
            {
                if (stream == null)
                {
                    throw new InvalidOperationException("The embedded TOCALL catalog is missing.");
                }

                using (var reader = new StreamReader(stream))
                {
                    var inToCalls = false;
                    ToCallEntry current = null;
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        var trimmed = line.Trim();
                        if (!inToCalls)
                        {
                            inToCalls = string.Equals(trimmed, "tocalls:", StringComparison.Ordinal);
                            continue;
                        }

                        if (trimmed.StartsWith("- tocall:", StringComparison.Ordinal))
                        {
                            if (current != null)
                            {
                                entries.Add(current);
                            }
                            current = new ToCallEntry
                            {
                                ToCall = ParseCatalogValue(trimmed.Substring("- tocall:".Length))
                            };
                        }
                        else if (current != null && trimmed.StartsWith("model:", StringComparison.Ordinal))
                        {
                            current.Model = ParseCatalogValue(trimmed.Substring("model:".Length));
                        }
                        else if (current != null && trimmed.StartsWith("vendor:", StringComparison.Ordinal))
                        {
                            current.Vendor = ParseCatalogValue(trimmed.Substring("vendor:".Length));
                        }
                    }

                    if (current != null)
                    {
                        entries.Add(current);
                    }
                }
            }

            return entries;
        }

        private static string ParseCatalogValue(string value)
        {
            value = value.Trim();
            if (value.Length >= 2 && ((value[0] == '"' && value[value.Length - 1] == '"') || (value[0] == '\'' && value[value.Length - 1] == '\'')))
            {
                value = value.Substring(1, value.Length - 2);
            }
            return value.Replace("\\\"", "\"").Replace("\\\\", "\\");
        }

        private sealed class TelemetryMetadata
        {
            public TelemetryMetadata()
            {
                Names = new string[13];
                Units = new string[13];
                Equations = new double[5][];
                BitSense = new bool[8];
                for (var i = 0; i < 5; i++)
                {
                    Names[i] = "A" + (i + 1).ToString(CultureInfo.InvariantCulture);
                    Units[i] = "";
                    Equations[i] = new[] { 0.0, 1.0, 0.0 };
                }
                for (var i = 0; i < 8; i++)
                {
                    Names[i + 5] = "D" + (i + 1).ToString(CultureInfo.InvariantCulture);
                    Units[i + 5] = "";
                    BitSense[i] = true;
                }
            }

            public string[] Names { get; private set; }
            public string[] Units { get; private set; }
            public double[][] Equations { get; private set; }
            public bool[] BitSense { get; private set; }
            public string Project { get; set; } = "";
        }

        private sealed class MicEDeviceEntry
        {
            public string Prefix { get; set; } = "";
            public string Suffix { get; set; } = "";
            public string Model { get; set; } = "";
            public string Vendor { get; set; } = "";
        }

        private sealed class ToCallEntry
        {
            public string ToCall { get; set; }
            public string Model { get; set; }
            public string Vendor { get; set; }
        }

        private static void AppendThirdPartyFields(StringBuilder result, string information, int encapsulationDepth)
        {
            result.AppendLine("APRS Data Type Identifier: Third-party Traffic");
            if (encapsulationDepth >= 4)
            {
                result.AppendLine("Third-party Packet: Maximum encapsulation depth reached.");
                return;
            }

            var innerPacket = information.Substring(1);
            var separator = innerPacket.IndexOf(':');
            var sourceEnd = innerPacket.IndexOf('>');
            if (separator <= 0 || sourceEnd <= 0 || sourceEnd >= separator)
            {
                result.Append("Third-party Packet Data: ");
                result.Append(innerPacket);
                return;
            }

            result.AppendLine("Decapsulated Third-party Packet:");
            result.AppendLine(Interpret(innerPacket, encapsulationDepth + 1));
        }

        private static void AppendInformationFields(StringBuilder result, string information, string sourceCallsign)
        {
            if (information.Length == 0)
            {
                result.Append("Information: Empty information field.");
                return;
            }

            switch (information[0])
            {
                case '!':
                case '=':
                    result.AppendLine("APRS Data Type Identifier: Position Report");
                    AppendPositionFields(result, information, 1);
                    break;

                case '/':
                case '@':
                    result.AppendLine("APRS Data Type Identifier: Timestamped Position Report");
                    if (information.Length >= 8)
                    {
                        result.Append("Timestamp: ");
                        result.Append(information.Substring(1, 7));
                        result.AppendLine(" UTC");
                        AppendPositionFields(result, information, 8);
                    }
                    else
                    {
                        result.Append("Information: ");
                        result.Append(information);
                    }
                    break;

                case ':':
                    AppendMessageFields(result, information);
                    break;

                case '>':
                    result.AppendLine("APRS Data Type Identifier: Station Status");
                    result.Append("Status: ");
                    result.Append(information.Substring(1));
                    break;

                case '_':
                    result.AppendLine("APRS Data Type Identifier: Weather Report");
                    AppendPositionlessWeatherFields(result, information.Substring(1));
                    break;

                case ';':
                    AppendObjectFields(result, information);
                    break;

                case ')':
                    result.AppendLine("APRS Data Type Identifier: Item Report");
                    result.Append("Item Data: ");
                    result.Append(information.Substring(1));
                    break;

                case '?':
                    result.AppendLine("APRS Data Type Identifier: Station Query");
                    result.Append("Query: ");
                    result.Append(information.Substring(1));
                    break;

                case '<':
                    result.AppendLine("APRS Data Type Identifier: Station Capabilities");
                    AppendStationCapabilities(result, information.Substring(1));
                    break;

                case '$':
                    result.AppendLine("APRS Data Type Identifier: NMEA Position Report");
                    result.Append("NMEA Data: ");
                    result.Append(information);
                    break;

                case 'T':
                    result.AppendLine("APRS Data Type Identifier: Telemetry");
                    if (information.StartsWith("T#", StringComparison.Ordinal))
                    {
                        AppendTelemetryFields(result, sourceCallsign, information.Substring(2), false);
                    }
                    else
                    {
                        result.Append("Telemetry Data: ");
                        result.Append(information.Substring(1));
                    }
                    break;

                case '|':
                    result.AppendLine("APRS Data Type Identifier: Base-91 Telemetry");
                    AppendTelemetryFields(result, sourceCallsign, information.Substring(1), true);
                    break;

                default:
                    result.AppendLine("APRS Data Type Identifier: APRS Text");
                    result.Append("Information: ");
                    result.Append(information);
                    break;
            }
        }

        private static void AppendStationCapabilities(StringBuilder result, string capabilities)
        {
            var otherCapabilities = new List<string>();
            foreach (var capability in capabilities.Split(','))
            {
                var item = capability.Trim();
                if (item.Length == 0)
                {
                    continue;
                }

                if (string.Equals(item, "IGATE", StringComparison.OrdinalIgnoreCase))
                {
                    result.AppendLine("Station Type: Internet Gateway (IGate)");
                    continue;
                }

                var separator = item.IndexOf('=');
                if (separator > 0)
                {
                    var name = item.Substring(0, separator).Trim();
                    var value = item.Substring(separator + 1).Trim();
                    long count;
                    if (long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out count))
                    {
                        if (string.Equals(name, "MSG_CNT", StringComparison.OrdinalIgnoreCase))
                        {
                            result.AppendLine("Messages Transmitted: " + count.ToString(CultureInfo.InvariantCulture));
                            continue;
                        }
                        if (string.Equals(name, "LOC_CNT", StringComparison.OrdinalIgnoreCase))
                        {
                            result.AppendLine("Local Stations: " + count.ToString(CultureInfo.InvariantCulture));
                            continue;
                        }
                    }
                }

                otherCapabilities.Add(item);
            }

            if (otherCapabilities.Count > 0)
            {
                result.Append("Other Station Capabilities: ");
                result.Append(string.Join(", ", otherCapabilities));
            }
        }

        private static void UpdateTelemetryMetadata(string information)
        {
            if (information.Length < 12 || information[0] != ':' || information[10] != ':')
            {
                return;
            }

            var station = information.Substring(1, 9).Trim();
            var message = information.Substring(11);
            if (station.Length == 0)
            {
                return;
            }

            lock (TelemetryMetadataLock)
            {
                TelemetryMetadata metadata;
                if (!TelemetryMetadataByStation.TryGetValue(station, out metadata))
                {
                    metadata = new TelemetryMetadata();
                    TelemetryMetadataByStation.Add(station, metadata);
                }

                if (message.StartsWith("PARM.", StringComparison.Ordinal))
                {
                    UpdateTelemetryLabels(metadata.Names, message.Substring(5), true);
                }
                else if (message.StartsWith("UNIT.", StringComparison.Ordinal))
                {
                    UpdateTelemetryLabels(metadata.Units, message.Substring(5), false);
                }
                else if (message.StartsWith("EQNS.", StringComparison.Ordinal))
                {
                    var values = message.Substring(5).Split(',');
                    for (var channel = 0; channel < 5 && (channel * 3) + 2 < values.Length; channel++)
                    {
                        double a;
                        double b;
                        double c;
                        if (double.TryParse(values[channel * 3], NumberStyles.Float, CultureInfo.InvariantCulture, out a) &&
                            double.TryParse(values[channel * 3 + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out b) &&
                            double.TryParse(values[channel * 3 + 2], NumberStyles.Float, CultureInfo.InvariantCulture, out c) &&
                            !double.IsNaN(a) && !double.IsInfinity(a) && !double.IsNaN(b) && !double.IsInfinity(b) &&
                            !double.IsNaN(c) && !double.IsInfinity(c))
                        {
                            metadata.Equations[channel][0] = a;
                            metadata.Equations[channel][1] = b;
                            metadata.Equations[channel][2] = c;
                        }
                    }
                }
                else if (message.StartsWith("BITS.", StringComparison.Ordinal))
                {
                    var bits = message.Substring(5);
                    if (bits.Length >= 8)
                    {
                        var validSense = true;
                        for (var i = 0; i < 8; i++)
                        {
                            if (bits[i] != '0' && bits[i] != '1')
                            {
                                validSense = false;
                                break;
                            }
                        }
                        if (validSense)
                        {
                            for (var i = 0; i < 8; i++)
                            {
                                metadata.BitSense[i] = bits[i] == '1';
                            }
                            var projectStart = 8;
                            if (bits.Length > projectStart && bits[projectStart] == ',')
                            {
                                projectStart++;
                            }
                            metadata.Project = bits.Substring(projectStart);
                        }
                    }
                }
            }
        }

        private static void UpdateTelemetryLabels(string[] labels, string values, bool ignoreHyphen)
        {
            var entries = values.Split(',');
            for (var i = 0; i < entries.Length && i < labels.Length; i++)
            {
                var label = entries[i].Trim();
                if (label.Length > 0 && (!ignoreHyphen || label != "-"))
                {
                    labels[i] = label;
                }
            }
        }

        private static void AppendTelemetryFields(StringBuilder result, string sourceCallsign, string data, bool base91)
        {
            TelemetryMetadata metadata;
            lock (TelemetryMetadataLock)
            {
                if (!TelemetryMetadataByStation.TryGetValue(sourceCallsign, out metadata))
                {
                    metadata = new TelemetryMetadata();
                }
            }

            string sequence;
            var analogValues = new double?[5];
            var digitalValues = new int?[8];
            var comments = "";
            var invalid = false;
            var availableAnalogChannels = 0;
            var standardFieldCount = 0;

            if (base91)
            {
                var delimiter = data.IndexOf('|');
                var encoded = delimiter >= 0 ? data.Substring(0, delimiter) : data;
                comments = delimiter >= 0 ? data.Substring(delimiter + 1) : "";
                if (encoded.Length < 4 || encoded.Length > 14 || (encoded.Length & 1) != 0)
                {
                    result.Append("Telemetry Data: ");
                    result.Append(data);
                    return;
                }

                var pairs = encoded.Length / 2;
                var decoded = new int[pairs];
                for (var i = 0; i < pairs; i++)
                {
                    var high = encoded[i * 2] - '!';
                    var low = encoded[i * 2 + 1] - '!';
                    if (high < 0 || high > 90 || low < 0 || low > 90)
                    {
                        invalid = true;
                        break;
                    }
                    decoded[i] = high * 91 + low;
                }
                if (invalid)
                {
                    result.Append("Telemetry Data: ");
                    result.Append(data);
                    return;
                }

                sequence = decoded[0].ToString(CultureInfo.InvariantCulture);
                availableAnalogChannels = Math.Min(5, pairs - 1);
                for (var i = 1; i < pairs && i <= 5; i++)
                {
                    analogValues[i - 1] = decoded[i];
                }
                if (pairs == 7)
                {
                    for (var i = 0; i < 8; i++)
                    {
                        digitalValues[i] = (decoded[6] >> i) & 1;
                    }
                }
            }
            else
            {
                var fields = data.Split(',');
                standardFieldCount = fields.Length;
                if (fields.Length == 0)
                {
                    result.Append("Telemetry Data: ");
                    result.Append(data);
                    return;
                }
                sequence = fields[0].Trim();
                int sequenceNumber;
                if (!int.TryParse(sequence, NumberStyles.Integer, CultureInfo.InvariantCulture, out sequenceNumber))
                {
                    result.Append("Telemetry Data: ");
                    result.Append(data);
                    return;
                }

                for (var i = 0; i < 5 && i + 1 < fields.Length; i++)
                {
                    var valueText = fields[i + 1].Trim();
                    double value;
                    if (valueText.Length > 0)
                    {
                        if (double.TryParse(valueText, NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
                            !double.IsNaN(value) && !double.IsInfinity(value))
                        {
                            analogValues[i] = value;
                        }
                        else
                        {
                            invalid = true;
                        }
                    }
                }

                if (fields.Length > 6)
                {
                    var digitalText = fields[6];
                    if (digitalText.Length < 8)
                    {
                        invalid = true;
                    }
                    for (var i = 0; i < 8 && i < digitalText.Length; i++)
                    {
                        if (digitalText[i] == '0' || digitalText[i] == '1')
                        {
                            digitalValues[i] = digitalText[i] - '0';
                        }
                        else
                        {
                            invalid = true;
                            break;
                        }
                    }
                    if (digitalText.Length > 8)
                    {
                        comments = digitalText.Substring(8);
                    }
                }
                if (fields.Length > 7)
                {
                    var extra = string.Join(",", fields, 7, fields.Length - 7);
                    comments = comments.Length > 0 ? comments + "," + extra : extra;
                }
            }

            if (metadata.Project.Length > 0)
            {
                result.Append("Telemetry Project: ");
                result.AppendLine(metadata.Project);
            }
            result.Append("Sequence: ");
            result.AppendLine(sequence);
            for (var i = 0; i < analogValues.Length; i++)
            {
                if (!analogValues[i].HasValue && (base91 ? i < availableAnalogChannels : i + 1 < standardFieldCount))
                {
                    result.Append(metadata.Names[i]);
                    result.AppendLine(": Unknown");
                    continue;
                }
                if (analogValues[i].HasValue)
                {
                    var equation = metadata.Equations[i];
                    var rawValue = analogValues[i].Value;
                    var value = equation[0] * rawValue * rawValue + equation[1] * rawValue + equation[2];
                    result.Append(metadata.Names[i]);
                    result.Append(": ");
                    result.Append(double.IsNaN(value) || double.IsInfinity(value) ? "Invalid calibrated value" : value.ToString("0.###", CultureInfo.InvariantCulture));
                    if (metadata.Units[i].Length > 0)
                    {
                        result.Append(' ');
                        result.Append(metadata.Units[i]);
                    }
                    result.AppendLine();
                }
            }

            for (var i = 0; i < digitalValues.Length; i++)
            {
                if (!digitalValues[i].HasValue)
                {
                    continue;
                }
                var value = metadata.BitSense[i] ? digitalValues[i].Value : 1 - digitalValues[i].Value;
                result.Append(metadata.Names[i + 5]);
                result.Append(": ");
                result.Append(value.ToString(CultureInfo.InvariantCulture));
                if (metadata.Units[i + 5].Length > 0)
                {
                    result.Append(' ');
                    result.Append(metadata.Units[i + 5]);
                }
                result.AppendLine();
            }
            if (comments.Length > 0)
            {
                result.Append("Telemetry Comment: ");
                result.Append(comments);
                result.AppendLine();
            }
            if (invalid)
            {
                result.AppendLine("Telemetry Note: Some channel values were invalid or incomplete.");
                result.Append("Telemetry Raw Data: ");
                result.Append(data);
                result.AppendLine();
            }
        }

        private static void AppendMessageFields(StringBuilder result, string information)
        {
            result.AppendLine("APRS Data Type Identifier: Message");
            if (information.Length < 11 || information[10] != ':')
            {
                result.Append("Information: ");
                result.Append(information.Substring(1));
                return;
            }

            result.Append("Recipient: ");
            result.AppendLine(information.Substring(1, 9).TrimEnd());
            var message = information.Substring(11);
            var messageIdStart = message.IndexOf('{');
            if (messageIdStart >= 0)
            {
                result.Append("Message ID: ");
                result.AppendLine(message.Substring(messageIdStart + 1));
                message = message.Substring(0, messageIdStart);
            }
            result.Append("Message: ");
            result.Append(message);
        }

        private static void AppendObjectFields(StringBuilder result, string information)
        {
            result.AppendLine("APRS Data Type Identifier: Object Report");
            if (information.Length < 18)
            {
                result.Append("Information: ");
                result.Append(information.Substring(1));
                return;
            }

            result.Append("Object Name: ");
            result.AppendLine(information.Substring(1, 9).TrimEnd());
            result.Append("Object State: ");
            result.AppendLine(information[10] == '*' ? "Live" : "Killed");
            result.Append("Timestamp: ");
            result.AppendLine(information.Substring(11, 7));
            AppendPositionFields(result, information, 18);
        }

        private static void AppendPositionlessWeatherFields(StringBuilder result, string weatherData)
        {
            var offset = 0;
            var decodedAny = false;
            if (weatherData.Length >= 7 && IsDigitSequence(weatherData, 0, 3) && weatherData[3] == '/' && IsDigitSequence(weatherData, 4, 3))
            {
                var direction = int.Parse(weatherData.Substring(0, 3), CultureInfo.InvariantCulture);
                var speedKnots = int.Parse(weatherData.Substring(4, 3), CultureInfo.InvariantCulture);
                if (direction <= 360)
                {
                    result.AppendLine("Wind Direction: " + direction.ToString(CultureInfo.InvariantCulture) + " degrees");
                    result.AppendLine("Wind Speed: " + FormatSpeedKmh(speedKnots));
                    decodedAny = true;
                    offset = 7;
                }
            }
            else if (TryConsumeWeatherValue(weatherData, ref offset, 'c', 3, out var directionMph, out var hasDirection) &&
                TryConsumeWeatherValue(weatherData, ref offset, 's', 3, out var speedMph, out var hasWindSpeed))
            {
                if (hasDirection && directionMph <= 360)
                {
                    result.AppendLine("Wind Direction: " + directionMph.ToString("0", CultureInfo.InvariantCulture) + " degrees");
                    decodedAny = true;
                }
                if (hasWindSpeed)
                {
                    result.AppendLine("Wind Speed: " + FormatSpeedFromMph(speedMph));
                    decodedAny = true;
                }
            }

            while (offset < weatherData.Length)
            {
                var fieldOffset = offset;
                var marker = weatherData[offset];
                var width = marker == 'h' ? 2 : marker == 'b' ? 5 : marker == 'g' || marker == 't' || marker == 'r' || marker == 'p' || marker == 'P' || marker == 's' ? 3 : 0;
                if (width == 0 || !TryConsumeWeatherValue(weatherData, ref offset, marker, width, out var value, out var hasValue))
                {
                    offset = fieldOffset;
                    break;
                }
                if (!hasValue)
                {
                    continue;
                }

                switch (marker)
                {
                    case 'g':
                        result.AppendLine("Wind Gust: " + FormatSpeedFromMph(value));
                        decodedAny = true;
                        break;
                    case 't':
                        var celsius = (value - 32) * 5 / 9;
                        result.AppendLine("Temperature: " + value.ToString("0.#", CultureInfo.InvariantCulture) + " °F (" + celsius.ToString("0.#", CultureInfo.InvariantCulture) + " °C)");
                        decodedAny = true;
                        break;
                    case 'r':
                        AppendRainField(result, "last hour", value);
                        decodedAny = true;
                        break;
                    case 'p':
                        AppendRainField(result, "last 24 hours", value);
                        decodedAny = true;
                        break;
                    case 'P':
                        AppendRainField(result, "since midnight", value);
                        decodedAny = true;
                        break;
                    case 'h':
                        var humidity = value == 0 ? 100 : (int)value;
                        result.AppendLine("Humidity: " + humidity.ToString(CultureInfo.InvariantCulture) + "%");
                        decodedAny = true;
                        break;
                    case 'b':
                        result.AppendLine("Barometric Pressure: " + (value / 10).ToString("0.0", CultureInfo.InvariantCulture) + " hPa");
                        decodedAny = true;
                        break;
                    case 's':
                        result.AppendLine("Snowfall (last 24 hours): " + value.ToString("0.##", CultureInfo.InvariantCulture) + " in (" + (value * 25.4).ToString("0.##", CultureInfo.InvariantCulture) + " mm)");
                        decodedAny = true;
                        break;
                }
            }

            var remaining = weatherData.Substring(offset).Trim();
            AppendCommentAltitude(result, ref remaining);
            if (remaining.Length > 0)
            {
                result.Append("Weather Comment: ");
                result.Append(remaining);
            }
            else if (!decodedAny)
            {
                result.Append("Weather Data: ");
                result.Append(weatherData);
            }
        }

        private static bool TryConsumeWeatherValue(string data, ref int offset, char marker, int width, out double value, out bool hasValue)
        {
            value = 0;
            hasValue = false;
            if (offset >= data.Length || data[offset] != marker || data.Length - offset - 1 < width)
            {
                return false;
            }

            var field = data.Substring(offset + 1, width);
            offset += width + 1;
            if (field.Trim('.').Trim().Length == 0)
            {
                return true;
            }

            if (!double.TryParse(field, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            {
                offset -= width + 1;
                return false;
            }
            hasValue = true;
            return true;
        }

        private static void AppendRainField(StringBuilder result, string period, double hundredthsOfInch)
        {
            var inches = hundredthsOfInch / 100;
            var millimeters = inches * 25.4;
            result.AppendLine("Rain " + period + ": " + inches.ToString("0.00", CultureInfo.InvariantCulture) + " in (" + millimeters.ToString("0.0", CultureInfo.InvariantCulture) + " mm)");
        }

        private static string FormatSpeedFromMph(double speedMph)
        {
            var speedKnots = speedMph * 0.868976;
            var speedKmh = speedMph * 1.609344;
            return speedKnots.ToString("0.#", CultureInfo.InvariantCulture) + " knots (" + speedKmh.ToString("0", CultureInfo.InvariantCulture) + " km/h)";
        }

        private static void AppendCommentFields(StringBuilder result, string comment, char symbol)
        {
            comment = comment.Trim();
            while (true)
            {
                if (comment.Length >= 7 && IsDigitSequence(comment, 0, 3) && comment[3] == '/' && IsDigitSequence(comment, 4, 3))
                {
                    var direction = int.Parse(comment.Substring(0, 3), CultureInfo.InvariantCulture);
                    var speed = int.Parse(comment.Substring(4, 3), CultureInfo.InvariantCulture);
                    if (direction > 360)
                    {
                        break;
                    }
                    if (symbol == '_')
                    {
                        result.AppendLine("Wind Direction: " + direction.ToString(CultureInfo.InvariantCulture) + " degrees");
                        result.AppendLine("Wind Speed: " + FormatSpeedKmh(speed));
                    }
                    else
                    {
                        result.AppendLine("Course: " + (direction == 360 ? 0 : direction).ToString(CultureInfo.InvariantCulture) + " degrees");
                        result.AppendLine("Speed: " + FormatSpeedKmh(speed));
                    }
                    comment = RemoveExtensionSeparator(comment.Substring(7));
                    continue;
                }

                if (comment.StartsWith("PHG", StringComparison.Ordinal) && comment.Length >= 7 && IsDigitSequence(comment, 3, 4))
                {
                    var powerCode = comment[3] - '0';
                    var heightCode = comment[4] - '0';
                    var gainCode = comment[5] - '0';
                    var directivityCode = comment[6] - '0';
                    var heightFeet = 10 * (1 << heightCode);
                    var heightMeters = (int)Math.Round(heightFeet * 0.3048, MidpointRounding.AwayFromZero);
                    string[] directivities = { "Omnidirectional", "Northeast", "East", "Southeast", "South", "Southwest", "West", "Northwest", "North" };
                    result.AppendLine("Station Power: " + (powerCode * powerCode).ToString(CultureInfo.InvariantCulture) + " W");
                    result.AppendLine("Effective Antenna Height (HAAT): " + heightFeet.ToString(CultureInfo.InvariantCulture) + " ft (" + heightMeters.ToString(CultureInfo.InvariantCulture) + " m)");
                    result.AppendLine("Antenna Gain: " + gainCode.ToString(CultureInfo.InvariantCulture) + " dBi");
                    result.AppendLine("Directivity: " + (directivityCode < directivities.Length ? directivities[directivityCode] : "Unknown"));
                    comment = RemoveExtensionSeparator(comment.Substring(7));
                    continue;
                }

                if (comment.StartsWith("DFS", StringComparison.Ordinal) && comment.Length >= 7 && IsDigitSequence(comment, 3, 4))
                {
                    var signalStrengthCode = comment[3] - '0';
                    var heightCode = comment[4] - '0';
                    var gainCode = comment[5] - '0';
                    var directivityCode = comment[6] - '0';
                    var heightFeet = 10 * (1 << heightCode);
                    var heightMeters = (int)Math.Round(heightFeet * 0.3048, MidpointRounding.AwayFromZero);
                    string[] directivities = { "Omnidirectional", "Northeast", "East", "Southeast", "South", "Southwest", "West", "Northwest", "North" };
                    result.AppendLine("DF Signal Strength Code: " + signalStrengthCode.ToString(CultureInfo.InvariantCulture));
                    result.AppendLine("Effective Antenna Height (HAAT): " + heightFeet.ToString(CultureInfo.InvariantCulture) + " ft (" + heightMeters.ToString(CultureInfo.InvariantCulture) + " m)");
                    result.AppendLine("Antenna Gain: " + gainCode.ToString(CultureInfo.InvariantCulture) + " dBi");
                    if (directivityCode < directivities.Length)
                    {
                        result.AppendLine("Directivity: " + directivities[directivityCode]);
                    }
                    comment = RemoveExtensionSeparator(comment.Substring(7));
                    continue;
                }

                if (comment.StartsWith("RNG", StringComparison.Ordinal) && comment.Length >= 7 && IsDigitSequence(comment, 3, 4))
                {
                    var rangeMiles = int.Parse(comment.Substring(3, 4), CultureInfo.InvariantCulture);
                    result.AppendLine("Pre-calculated Radio Range: " + rangeMiles.ToString(CultureInfo.InvariantCulture) + " miles");
                    comment = RemoveExtensionSeparator(comment.Substring(7));
                    continue;
                }

                break;
            }

            if (symbol == '_')
            {
                AppendPositionWeatherFields(result, ref comment);
            }
            AppendCommentAltitude(result, ref comment);

            if (comment.Length > 0)
            {
                result.Append("Comment: ");
                result.Append(comment);
            }
        }

        private static void AppendCommentAltitude(StringBuilder result, ref string comment)
        {
            var marker = comment.IndexOf("/A=", StringComparison.Ordinal);
            while (marker >= 0)
            {
                var valueOffset = marker + 3;
                if (comment.Length - valueOffset >= 6 &&
                    int.TryParse(comment.Substring(valueOffset, 6), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var altitudeFeet))
                {
                    var altitudeMeters = (int)Math.Round(altitudeFeet * 0.3048, MidpointRounding.AwayFromZero);
                    result.AppendLine("Altitude: " + altitudeFeet.ToString(CultureInfo.InvariantCulture) + " ft (" + altitudeMeters.ToString(CultureInfo.InvariantCulture) + " m)");
                    var beforeAltitude = comment.Substring(0, marker).TrimEnd();
                    var afterAltitude = comment.Substring(valueOffset + 6).TrimStart();
                    comment = beforeAltitude.Length > 0 && afterAltitude.Length > 0
                        ? beforeAltitude + " " + afterAltitude
                        : beforeAltitude + afterAltitude;
                    marker = comment.IndexOf("/A=", StringComparison.Ordinal);
                }
                else
                {
                    marker = comment.IndexOf("/A=", valueOffset, StringComparison.Ordinal);
                }
            }
        }

        private static void AppendPositionWeatherFields(StringBuilder result, ref string comment)
        {
            var offset = comment.StartsWith(".../...", StringComparison.Ordinal) ? 7 : 0;
            if (TryConsumeWeatherValue(comment, ref offset, 'g', 3, out var gustMph, out var hasGust) && hasGust)
            {
                result.AppendLine("Wind Gust: " + FormatSpeedFromMph(gustMph));
            }
            if (TryConsumeWeatherValue(comment, ref offset, 't', 3, out var temperatureF, out var hasTemperature) && hasTemperature)
            {
                var temperatureC = (temperatureF - 32) * 5 / 9;
                result.AppendLine("Temperature: " + temperatureF.ToString("0.#", CultureInfo.InvariantCulture) + " °F (" + temperatureC.ToString("0.#", CultureInfo.InvariantCulture) + " °C)");
            }

            while (offset < comment.Length)
            {
                var marker = comment[offset];
                var width = marker == 'h' ? 2 : marker == 'b' ? 5 : marker == 'r' || marker == 'p' || marker == 'P' ? 3 : 0;
                if (width == 0 || !TryConsumeWeatherValue(comment, ref offset, marker, width, out var value, out var hasValue))
                {
                    break;
                }
                if (!hasValue)
                {
                    continue;
                }

                switch (marker)
                {
                    case 'r':
                        AppendRainField(result, "Last Hr", value);
                        break;
                    case 'p':
                        AppendRainField(result, "Last 24 Hr", value);
                        break;
                    case 'P':
                        AppendRainField(result, "Since Midnight", value);
                        break;
                    case 'h':
                        var humidity = value == 0 ? 100 : (int)value;
                        result.AppendLine("Humidity: " + humidity.ToString(CultureInfo.InvariantCulture) + "%");
                        break;
                    case 'b':
                        result.AppendLine("Barometric Pressure: " + (value / 10).ToString("0.0", CultureInfo.InvariantCulture) + " hPa");
                        break;
                }
            }

            comment = comment.Substring(offset).Trim();
            if (offset > 0 && comment.StartsWith(".", StringComparison.Ordinal))
            {
                comment = comment.Substring(1).TrimStart();
            }
        }

        private static string RemoveExtensionSeparator(string comment)
        {
            comment = comment.TrimStart();
            if (comment.StartsWith("/A=", StringComparison.Ordinal))
            {
                return comment.Trim();
            }
            if (comment.StartsWith("/", StringComparison.Ordinal))
            {
                comment = comment.Substring(1);
            }
            return comment.Trim();
        }

        private static bool IsDigitSequence(string value, int offset, int length)
        {
            if (offset < 0 || length < 0 || value.Length - offset < length)
            {
                return false;
            }
            for (var i = offset; i < offset + length; i++)
            {
                if (value[i] < '0' || value[i] > '9')
                {
                    return false;
                }
            }
            return true;
        }

        private static void AppendPositionFields(StringBuilder result, string information, int offset)
        {
            if (offset < 0 || offset >= information.Length)
            {
                result.Append("Position Data: ");
                return;
            }

            if (information.Length - offset >= 19)
            {
                var latitude = ParseCoordinate(information, offset, true);
                var symbolTable = information[offset + 8];
                var longitude = ParseCoordinate(information, offset + 9, false);
                if (latitude != null && longitude != null)
                {
                    var symbol = information[offset + 18];
                    result.Append("Latitude: ");
                    result.AppendLine(latitude);
                    result.Append("Longitude: ");
                    result.AppendLine(longitude);
                    result.Append("Symbol: ");
                    result.AppendLine(DescribeSymbol(symbolTable, symbol));
                    var comment = information.Length > offset + 19 ? information.Substring(offset + 19) : "";
                    AppendCommentFields(result, comment, symbol);
                    return;
                }
            }

            if (information.Length - offset >= 13 && IsCompressedSymbolTable(information[offset]) &&
                IsBase91Sequence(information, offset + 1, 8))
            {
                AppendCompressedPositionFields(result, information, offset);
                return;
            }

            result.Append("Position Data: ");
            result.Append(information.Substring(offset));
        }

        private static void AppendCompressedPositionFields(StringBuilder result, string information, int offset)
        {
            var latitudeCode = DecodeBase91(information, offset + 1, 4);
            var longitudeCode = DecodeBase91(information, offset + 5, 4);
            var latitude = 90.0 - latitudeCode / 380926.0;
            var longitude = -180.0 + longitudeCode / 190463.0;
            if (latitude < -90.0 || latitude > 90.0 || longitude < -180.0 || longitude > 180.0)
            {
                result.Append("Information: Invalid compressed position coordinates.");
                return;
            }

            var table = information[offset];
            if (table >= 'a' && table <= 'j')
            {
                table = (char)('0' + table - 'a');
            }
            var symbol = information[offset + 9];
            result.AppendLine("Position Format: Compressed");
            result.Append("Latitude: ");
            result.AppendLine(FormatDecimalAprsCoordinate(latitude, true));
            result.Append("Longitude: ");
            result.AppendLine(FormatDecimalAprsCoordinate(longitude, false));
            result.Append("Symbol: ");
            result.AppendLine(DescribeSymbol(table, symbol));

            AppendCompressedCourseSpeedAltitude(result, information[offset + 10], information[offset + 11], information[offset + 12], symbol);
            var commentOffset = offset + 13;
            var comment = information.Length > commentOffset ? information.Substring(commentOffset) : "";
            AppendCommentFields(result, comment, symbol);
        }

        private static void AppendCompressedCourseSpeedAltitude(StringBuilder result, char courseCode, char speedCode, char typeCode, char symbol)
        {
            if (courseCode == ' ')
            {
                return;
            }
            if (!IsBase91(courseCode) || !IsBase91(speedCode) || !IsBase91(typeCode))
            {
                result.AppendLine("Compressed Course/Speed: Invalid encoding");
                return;
            }

            if (((typeCode - 33) & 0x18) == 0x10)
            {
                var altitudeFeet = (int)Math.Round(Math.Pow(1.002, (courseCode - 33) * 91 + speedCode - 33), MidpointRounding.AwayFromZero);
                var altitudeMeters = (int)Math.Round(altitudeFeet * 0.3048, MidpointRounding.AwayFromZero);
                result.AppendLine("Altitude: " + altitudeFeet.ToString(CultureInfo.InvariantCulture) + " ft (" + altitudeMeters.ToString(CultureInfo.InvariantCulture) + " m)");
                return;
            }

            if (courseCode == '{')
            {
                var rangeMiles = 2.0 * Math.Pow(1.08, speedCode - 33);
                result.AppendLine("Pre-calculated Radio Range: " + rangeMiles.ToString("0.0", CultureInfo.InvariantCulture) + " miles");
                return;
            }

            if (courseCode > 'z')
            {
                return;
            }

            var direction = (courseCode - 33) * 4;
            var speedKnots = Math.Pow(1.08, speedCode - 33) - 1.0;
            var speedKmh = (int)Math.Round(speedKnots * 1.852, MidpointRounding.AwayFromZero);
            if (symbol == '_')
            {
                result.AppendLine("Wind Direction: " + direction.ToString(CultureInfo.InvariantCulture) + " degrees");
                result.AppendLine("Wind Speed: " + speedKnots.ToString("0.#", CultureInfo.InvariantCulture) + " knots (" + speedKmh.ToString(CultureInfo.InvariantCulture) + " km/h)");
            }
            else
            {
                result.AppendLine("Course: " + direction.ToString(CultureInfo.InvariantCulture) + " degrees");
                result.AppendLine("Speed: " + speedKnots.ToString("0.#", CultureInfo.InvariantCulture) + " knots (" + speedKmh.ToString(CultureInfo.InvariantCulture) + " km/h)");
            }
        }

        private static bool IsCompressedSymbolTable(char character)
        {
            return character == '/' || character == '\\' || (character >= 'A' && character <= 'Z') || (character >= 'a' && character <= 'j');
        }

        private static bool IsBase91Sequence(string value, int offset, int length)
        {
            if (offset < 0 || value.Length - offset < length)
            {
                return false;
            }
            for (var i = offset; i < offset + length; i++)
            {
                if (!IsBase91(value[i]))
                {
                    return false;
                }
            }
            return true;
        }

        private static int DecodeBase91(string value, int offset, int length)
        {
            var decoded = 0;
            for (var i = offset; i < offset + length; i++)
            {
                decoded = decoded * 91 + value[i] - 33;
            }
            return decoded;
        }

        private static string FormatDecimalAprsCoordinate(double coordinate, bool latitude)
        {
            var hemisphere = coordinate < 0 ? (latitude ? 'S' : 'W') : (latitude ? 'N' : 'E');
            var absoluteCoordinate = Math.Abs(coordinate);
            var degrees = (int)Math.Floor(absoluteCoordinate);
            var minutes = (absoluteCoordinate - degrees) * 60.0;
            return FormatAprsCoordinate(degrees, minutes, hemisphere, latitude);
        }

        private static string DescribeMicESymbol(char symbolCode, char symbolTableId)
        {
            var overlayCode = new string(new[] { symbolCode, symbolTableId });
            string overlayDescription;
            if (SymbolOverlayEntries.TryGetValue(overlayCode, out overlayDescription))
            {
                return overlayDescription + " (" + DescribeSymbol('\\', symbolTableId) + ")";
            }

            return DescribeSymbol(symbolTableId, symbolCode);
        }

        private static string DescribeSymbol(char table, char symbol)
        {
            var isOverlayTable = char.IsLetterOrDigit(table);
            var alternateTable = table == '\\' || isOverlayTable;
            if (table != '/' && !alternateTable)
            {
                return "Reserved or unrecognized symbol table";
            }

            string description;
            switch (symbol)
            {
                case '!': description = alternateTable ? "Emergency" : "Police or sheriff"; break;
                case '"': description = "Reserved symbol"; break;
                case '#': description = alternateTable ? "Overlay digipeater" : "Digipeater"; break;
                case '$': description = alternateTable ? "Bank or ATM" : "Phone"; break;
                case '%': description = alternateTable ? "Power plant" : "DX cluster"; break;
                case '&': description = alternateTable ? "Gateway" : "HF gateway"; break;
                case '\'': description = alternateTable ? "Incident site" : "Small aircraft"; break;
                case '(': description = alternateTable ? "Cloudy" : "Mobile satellite"; break;
                case ')': description = alternateTable ? "Firenet or Earth-observation station" : "Wheelchair accessible"; break;
                case '*': description = alternateTable ? "Available symbol" : "Snowmobile"; break;
                case '+': description = alternateTable ? "Church" : "Red Cross"; break;
                case ',': description = alternateTable ? "Girl Scouts" : "Boy Scouts"; break;
                case '-': description = alternateTable ? "House (HF)" : "House (VHF)"; break;
                case '.': description = alternateTable ? "Question mark" : "X mark"; break;
                case '/': description = alternateTable ? "Destination waypoint" : "Red dot"; break;
                case '0': description = alternateTable ? "Circle" : "Numbered marker 0"; break;
                case '1': description = alternateTable ? "Available symbol" : "Numbered marker 1"; break;
                case '2': description = alternateTable ? "Available symbol" : "Numbered marker 2"; break;
                case '3': description = alternateTable ? "Available symbol" : "Numbered marker 3"; break;
                case '4': description = alternateTable ? "Available symbol" : "Numbered marker 4"; break;
                case '5': description = alternateTable ? "Available symbol" : "Numbered marker 5"; break;
                case '6': description = alternateTable ? "Available symbol" : "Numbered marker 6"; break;
                case '7': description = alternateTable ? "Available symbol" : "Numbered marker 7"; break;
                case '8': description = alternateTable ? "802.11 or network node" : "Numbered marker 8"; break;
                case '9': description = alternateTable ? "Gas station" : "Numbered marker 9"; break;
                case ':': description = alternateTable ? "Available symbol" : "Fire"; break;
                case ';': description = alternateTable ? "Park or picnic area" : "Campground"; break;
                case '<': description = alternateTable ? "Advisory" : "Motorcycle"; break;
                case '=': description = alternateTable ? "Available symbol" : "Railroad engine"; break;
                case '>': description = alternateTable ? "Overlay vehicle" : "Car"; break;
                case '?': description = alternateTable ? "Information kiosk" : "File server"; break;
                case '@': description = alternateTable ? "Hurricane or tropical storm" : "Horizon (precise position)"; break;
                case 'A': description = alternateTable ? "Overlay box (DTMF or RFID)" : "Aid station"; break;
                case 'B': description = alternateTable ? "Available symbol" : "Bulletin board"; break;
                case 'C': description = alternateTable ? "Coast Guard" : "Canoe"; break;
                case 'D': description = alternateTable ? "Depot" : "Unassigned symbol"; break;
                case 'E': description = alternateTable ? "Smoke or visibility hazard" : "Event"; break;
                case 'F': description = alternateTable ? "Available symbol" : "Farm vehicle"; break;
                case 'G': description = alternateTable ? "Available symbol" : "Grid square"; break;
                case 'H': description = alternateTable ? "Haze or hazard" : "Hotel"; break;
                case 'I': description = alternateTable ? "Rain shower" : "TCP/IP station"; break;
                case 'J': description = alternateTable ? "Available symbol" : "Unassigned symbol"; break;
                case 'K': description = alternateTable ? "Kenwood handheld radio" : "School"; break;
                case 'L': description = alternateTable ? "Lighthouse" : "Computer user"; break;
                case 'M': description = alternateTable ? "MARS station" : "MacAPRS station"; break;
                case 'N': description = alternateTable ? "Navigation buoy" : "NTS station"; break;
                case 'O': description = alternateTable ? "Balloon or rocket" : "Balloon"; break;
                case 'P': description = alternateTable ? "Parking" : "Police"; break;
                case 'Q': description = alternateTable ? "Earthquake" : "Unassigned symbol"; break;
                case 'R': description = alternateTable ? "Restaurant" : "Recreational vehicle"; break;
                case 'S': description = alternateTable ? "Satellite or Pacsat" : "Shuttle"; break;
                case 'T': description = alternateTable ? "Thunderstorm" : "SSTV"; break;
                case 'U': description = alternateTable ? "Sunny" : "Bus"; break;
                case 'V': description = alternateTable ? "VORTAC navigation aid" : "Amateur television"; break;
                case 'W': description = alternateTable ? "Overlay weather station" : "National Weather Service site"; break;
                case 'X': description = alternateTable ? "Pharmacy" : "Helicopter"; break;
                case 'Y': description = alternateTable ? "Radio or radio device" : "Sailboat"; break;
                case 'Z': description = alternateTable ? "Available symbol" : "WinAPRS station"; break;
                case '[': description = alternateTable ? "Wall cloud or person with overlay" : "Person"; break;
                case '\\': description = alternateTable ? "Overlay GPS symbol" : "DF triangle"; break;
                case ']': description = alternateTable ? "Available symbol" : "Mail or post office"; break;
                case '^': description = alternateTable ? "Overlay aircraft" : "Large aircraft"; break;
                case '_': description = alternateTable ? "Overlay weather station" : "Weather station"; break;
                case '`': description = alternateTable ? "Rain" : "Dish antenna"; break;
                case 'a': description = alternateTable ? "ARRL or amateur radio organization" : "Ambulance"; break;
                case 'b': description = alternateTable ? "Available symbol" : "Bicycle"; break;
                case 'c': description = alternateTable ? "Civil defense" : "Incident command post"; break;
                case 'd': description = alternateTable ? "DX spot" : "Fire department"; break;
                case 'e': description = alternateTable ? "Sleet" : "Horse"; break;
                case 'f': description = alternateTable ? "Funnel cloud" : "Fire truck"; break;
                case 'g': description = alternateTable ? "Gale flags" : "Glider"; break;
                case 'h': description = alternateTable ? "Store or building" : "Hospital"; break;
                case 'i': description = alternateTable ? "Point of interest" : "IOTA station"; break;
                case 'j': description = alternateTable ? "Work zone" : "Jeep"; break;
                case 'k': description = alternateTable ? "Special vehicle (SUV or ATV)" : "Truck"; break;
                case 'l': description = alternateTable ? "Area or map shape" : "Laptop"; break;
                case 'm': description = alternateTable ? "Value sign" : "Mic-E repeater"; break;
                case 'n': description = alternateTable ? "Overlay triangle" : "Node"; break;
                case 'o': description = alternateTable ? "Small circle" : "Emergency operations center"; break;
                case 'p': description = alternateTable ? "Available symbol" : "Rover"; break;
                case 'q': description = alternateTable ? "Available symbol" : "Grid square (high resolution)"; break;
                case 'r': description = alternateTable ? "Restrooms" : "Repeater"; break;
                case 's': description = alternateTable ? "Overlay ship or boat" : "Power boat"; break;
                case 't': description = alternateTable ? "Tornado" : "Truck stop"; break;
                case 'u': description = alternateTable ? "Overlay truck" : "18-wheel truck"; break;
                case 'v': description = alternateTable ? "Overlay van" : "Van"; break;
                case 'w': description = alternateTable ? "Flooding or landslide" : "Water station"; break;
                case 'x': description = alternateTable ? "Wreck or obstruction" : "xAPRS station"; break;
                case 'y': description = alternateTable ? "Skywarn" : "Yagi antenna"; break;
                case 'z': description = alternateTable ? "Overlay shelter" : "Unassigned symbol"; break;
                case '{': description = alternateTable ? "Available symbol" : "Unassigned symbol"; break;
                case '|': description = "TNC stream switch"; break;
                case '}': description = "Unassigned symbol"; break;
                case '~': description = "TNC stream switch"; break;
                default: description = "Unassigned symbol"; break;
            }

            if (isOverlayTable)
            {
                var overlayCode = new string(new[] { table, symbol });
                string overlayDescription;
                if (SymbolOverlayEntries.TryGetValue(overlayCode, out overlayDescription))
                {
                    return overlayDescription + " (" + description + ")";
                }
                return description + " (overlay " + table + ")";
            }
            return description;
        }

        private static Dictionary<string, string> LoadSymbolOverlayEntries()
        {
            var entries = new Dictionary<string, string>(StringComparer.Ordinal);
            using (var stream = typeof(AprsInterpreter).Assembly.GetManifestResourceStream("SDRSharp.APRS.symbols-new.txt"))
            {
                if (stream == null)
                {
                    throw new InvalidOperationException("The embedded APRS symbol overlay catalog is missing.");
                }

                using (var reader = new StreamReader(stream))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        var trimmed = line.Trim();
                        var equals = trimmed.IndexOf('=');
                        if (equals < 3 || !char.IsWhiteSpace(trimmed[2]))
                        {
                            continue;
                        }

                        var code = trimmed.Substring(0, 2);
                        if (code[0] == '/' || code[0] == '\\')
                        {
                            continue;
                        }

                        var description = trimmed.Substring(equals + 1).Trim();
                        var footnote = description.IndexOf(" <=", StringComparison.Ordinal);
                        if (footnote >= 0)
                        {
                            description = description.Substring(0, footnote).TrimEnd();
                        }
                        if (description.EndsWith("*", StringComparison.Ordinal))
                        {
                            description = description.Substring(0, description.Length - 1).TrimEnd();
                        }
                        if (description.Length > 0)
                        {
                            entries[code] = description;
                        }
                    }
                }
            }
            return entries;
        }

        private static string ParseCoordinate(string information, int offset, bool latitude)
        {
            var degreeDigits = latitude ? 2 : 3;
            var requiredLength = degreeDigits + 6;
            if (information.Length - offset < requiredLength)
            {
                return null;
            }

            var degrees = 0;
            for (var i = 0; i < degreeDigits; i++)
            {
                var digit = information[offset + i] - '0';
                if (digit < 0 || digit > 9)
                {
                    return null;
                }
                degrees = degrees * 10 + digit;
            }

            if (information[offset + degreeDigits + 2] != '.')
            {
                return null;
            }

            var minutesText = information.Substring(offset + degreeDigits, 5);
            double minutes;
            if (!double.TryParse(minutesText, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out minutes) || minutes >= 60.0)
            {
                return null;
            }

            var hemisphere = information[offset + degreeDigits + 5];
            if ((latitude && hemisphere != 'N' && hemisphere != 'S') || (!latitude && hemisphere != 'E' && hemisphere != 'W'))
            {
                return null;
            }

            return FormatAprsCoordinate(degrees, minutes, hemisphere, latitude);
        }

        private static string FormatAprsCoordinate(int degrees, double minutes, char hemisphere, bool latitude)
        {
            var roundedMinutes = Math.Round(minutes, 2, MidpointRounding.AwayFromZero);
            if (roundedMinutes >= 60.0)
            {
                degrees++;
                roundedMinutes = 0;
            }

            return degrees.ToString(latitude ? "00" : "0", CultureInfo.InvariantCulture) + "°" +
                roundedMinutes.ToString("0.00", CultureInfo.InvariantCulture) + "' " + hemisphere;
        }
    }
}
