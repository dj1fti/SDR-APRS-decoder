# SDR# APRS Decoder

The plugin decodes 1200-baud AFSK APRS packets from SDR#'s `MonitorAF` audio stream. It validates AX.25 frame checksums and displays UI frames with the APRS PID (`0xF0`) in TNC 2.0-style `source>destination,path:information` format. It does not retune SDR# or transmit.

## Use

1. Start SDR# and choose **Baseband File Player** as the source.
2. Open the IQ recording, select **NFM**, and tune to **144.800 MHz**. This capture is centred on 144.800 MHz; use a filter wide enough for the 1200 Hz and 2200 Hz audio tones.
3. Open **Plugins > FFT : APRS Decoder**. Use **Region 1**, **Region 2**, **Japan**, **Australia**, **New Zealand**, or **ISS** to tune SDR# to that APRS frequency with NFM and a 12.5 kHz filter. Enable the decoder, and select **Show decoded packets** to view raw TNC 2.0 packets. Select **Show interpreted text** to open the separate **APRS Details** window. The **Save content...** button stays fixed at the top while entries scroll; use it to export the displayed details to a text file.
4. Each packet is shown first without a label, followed by decoded fields on separate rows, starting with **Source Address** and **Destination Address**. Recognized numeric source SSIDs are shown as their conventional APRS station roles. Destination TOCALL identifiers are looked up in the bundled catalog and shown with the associated model and vendor when known. Position symbols are described by their APRS meaning, including any overlay character. A blank row separates packets. Common fields include message recipient and text, position coordinates and symbol, status, weather, and object details.

APRS symbol descriptions follow the standard symbol table at https://www.aprs.org/symbols/symbolsX.txt. The bundled `tocalls.yaml` catalog is maintained by Hessu (OH7LZB) for aprs.fi and is licensed under CC BY-SA 2.0: http://creativecommons.org/licenses/by-sa/2.0/.

For live reception, use your local APRS frequency (144.800 MHz in much of Europe or 144.390 MHz in North America). The decoder uses the audio sample rate SDR# supplies and supports rates of 8 kHz or higher. Restart SDR# after rebuilding the plugin.

## Build and deploy

The project targets .NET 10 Windows and references the SDR# assemblies from `..\lib`. Run `dotnet build -c Release` in this folder. A successful build deploys the plugin to `..\sdrsharp-x64-next\Plugins\SDRSharp.APRS\`.
