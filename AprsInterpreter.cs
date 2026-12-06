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

        public static string Interpret(string packet)
        {
            var separator = packet.IndexOf(':');
            if (separator < 0)
            {
                return packet + "\r\nSource Address: Unknown\r\nDestination Address: Unknown\r\nInformation: Unrecognized packet format.";
            }

            var header = packet.Substring(0, separator);
            var information = packet.Substring(separator + 1);
            var sourceEnd = header.IndexOf('>');
            var source = sourceEnd > 0 ? TranslateAddress(header.Substring(0, sourceEnd)) : "Unknown";
            var destinationAndPath = sourceEnd >= 0 ? header.Substring(sourceEnd + 1) : "Unknown";
            var pathStart = destinationAndPath.IndexOf(',');
            var destination = TranslateDestination(pathStart >= 0 ? destinationAndPath.Substring(0, pathStart) : destinationAndPath);
            var path = pathStart >= 0 ? destinationAndPath.Substring(pathStart + 1) : "";

            var result = new StringBuilder();
            result.AppendLine(packet);
            result.Append("Source Address: ");
            result.AppendLine(source);
            result.Append("Destination Address: ");
            result.AppendLine(destination);
            if (path.Length > 0)
            {
                result.Append("Path: ");
                result.AppendLine(path);
            }
            AppendInformationFields(result, information);
            return result.ToString().TrimEnd('\r', '\n');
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
            return value;
        }

        private sealed class ToCallEntry
        {
            public string ToCall { get; set; }
            public string Model { get; set; }
            public string Vendor { get; set; }
        }

        private static void AppendInformationFields(StringBuilder result, string information)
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
                    result.AppendLine("Packet Type: Position Report");
                    AppendPositionFields(result, information, 1);
                    break;

                case '/':
                case '@':
                    result.AppendLine("Packet Type: Timestamped Position Report");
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
                    result.AppendLine("Packet Type: Station Status");
                    result.Append("Status: ");
                    result.Append(information.Substring(1));
                    break;

                case '_':
                    result.AppendLine("Packet Type: Weather Report");
                    result.Append("Weather Data: ");
                    result.Append(information.Substring(1));
                    break;

                case ';':
                    AppendObjectFields(result, information);
                    break;

                case ')':
                    result.AppendLine("Packet Type: Item Report");
                    result.Append("Item Data: ");
                    result.Append(information.Substring(1));
                    break;

                case '?':
                    result.AppendLine("Packet Type: Station Query");
                    result.Append("Query: ");
                    result.Append(information.Substring(1));
                    break;

                case '$':
                    result.AppendLine("Packet Type: NMEA Position Report");
                    result.Append("NMEA Data: ");
                    result.Append(information);
                    break;

                case 'T':
                    result.AppendLine("Packet Type: Telemetry");
                    result.Append("Telemetry Data: ");
                    result.Append(information.Substring(1));
                    break;

                default:
                    result.AppendLine("Packet Type: APRS Text");
                    result.Append("Information: ");
                    result.Append(information);
                    break;
            }
        }

        private static void AppendMessageFields(StringBuilder result, string information)
        {
            result.AppendLine("Packet Type: Message");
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
            result.AppendLine("Packet Type: Object Report");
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

        private static void AppendPositionFields(StringBuilder result, string information, int offset)
        {
            if (offset < 0 || information.Length - offset < 19)
            {
                result.Append("Position Data: ");
                result.Append(information.Substring(offset));
                return;
            }

            var latitude = ParseCoordinate(information, offset, true);
            var symbolTable = information[offset + 8];
            var longitude = ParseCoordinate(information, offset + 9, false);
            var symbol = information[offset + 18];
            if (latitude == null || longitude == null)
            {
                result.Append("Position Data: ");
                result.Append(information.Substring(offset));
                return;
            }

            result.Append("Latitude: ");
            result.AppendLine(latitude);
            result.Append("Longitude: ");
            result.AppendLine(longitude);
            result.Append("Symbol: ");
            result.AppendLine(DescribeSymbol(symbolTable, symbol));
            var comment = information.Length > offset + 19 ? information.Substring(offset + 19).Trim() : "";
            if (comment.Length > 0)
            {
                result.Append("Comment: ");
                result.Append(comment);
            }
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
                return description + " (overlay " + table + ")";
            }
            return description;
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

            var coordinate = degrees + minutes / 60.0;
            if (hemisphere == 'S' || hemisphere == 'W')
            {
                coordinate = -coordinate;
            }
            return coordinate.ToString("0.00000", CultureInfo.InvariantCulture) + " " + hemisphere;
        }
    }
}
