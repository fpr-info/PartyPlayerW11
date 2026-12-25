// PartyPlayer W11 – portabler MP3-Player mit Überblendung
// Copyright (C) 2026 fpr-info.de – https://fpr-info.de/partyplayer-w11/
//
// This program is free software: you can redistribute it and/or modify it under the terms of the
// GNU Affero General Public License as published by the Free Software Foundation, version 3.
// This program is distributed in the hope that it will be useful, but WITHOUT ANY WARRANTY;
// without even the implied warranty of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.
// See the GNU Affero General Public License for more details: https://www.gnu.org/licenses/agpl-3.0.html
//
// Kompiliert mit dem in Windows enthaltenen C#-Compiler (.NET Framework 4.x), siehe build.cmd
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyTitle("PartyPlayer W11")]
[assembly: System.Reflection.AssemblyProduct("PartyPlayer W11")]
[assembly: System.Reflection.AssemblyCopyright("Copyright © 2026 fpr-info.de – Lizenz: GNU AGPL v3.0")]
[assembly: System.Reflection.AssemblyVersion("1.7.1.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.7.1.0")]

namespace PartyPlayer
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (!Prereq.Check()) return;
            Application.Run(new MainForm(args.Length > 0 ? args[0] : null));
        }
    }

    // ------------------------------------------------------------------ Voraussetzungen
    static class Prereq
    {
        public static bool Check()
        {
            // .NET Framework 4.5 oder neuer (Windows 10/11 bringen 4.8 mit)
            int release = 0;
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full"))
                    if (k != null) release = Convert.ToInt32(k.GetValue("Release", 0));
            }
            catch { }
            if (release > 0 && release < 378389)
            {
                if (MessageBox.Show("PartyPlayer benötigt .NET Framework 4.5 oder neuer (empfohlen 4.8).\n\n" +
                    "Download-Seite jetzt öffnen?", "PartyPlayer – Voraussetzung fehlt",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Error) == DialogResult.Yes)
                    TryStart("https://dotnet.microsoft.com/download/dotnet-framework/net48");
                return false;
            }

            // Windows Media Player (Wiedergabe-Engine für MP3)
            string err = null;
            Type t = Type.GetTypeFromProgID("WMPlayer.OCX");
            if (t == null) err = "nicht installiert";
            else
            {
                try
                {
                    object o = Activator.CreateInstance(t);
                    Marshal.ReleaseComObject(o);
                }
                catch (Exception ex) { err = ex.Message; }
            }
            if (err != null)
            {
                if (MessageBox.Show("Die Windows-Media-Player-Komponente fehlt (" + err + ").\n\n" +
                    "PartyPlayer nutzt sie zum Abspielen der MP3-Dateien. In Windows-N/KN-Editionen " +
                    "oder wenn sie deaktiviert wurde, muss sie nachinstalliert werden:\n" +
                    "Einstellungen › System › Optionale Features › Feature hinzufügen › " +
                    "„Windows Media Player (Legacy)“ bzw. „Media Feature Pack“.\n\n" +
                    "Optionale Features jetzt öffnen?", "PartyPlayer – Voraussetzung fehlt",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Error) == DialogResult.Yes)
                    TryStart("ms-settings:optionalfeatures");
                return false;
            }
            return true;
        }

        static void TryStart(string s) { try { Process.Start(s); } catch { } }
    }

    // ------------------------------------------------------------------ Track + ID3
    class Track
    {
        public string Path, FileName, Title, Artist;
        public DateTime Modified;
        public double Duration;      // Sekunden, beim Einlesen aus dem MPEG-Header bestimmt
        TrackDetails details;

        static readonly string[] FolderImages = { "cover.jpg", "folder.jpg", "front.jpg", "cover.png", "folder.png", "front.png", "albumart.jpg" };

        // Cover: zuerst eingebettet im MP3, sonst cover.jpg/folder.jpg im selben Ordner. Verkleinert auf max. 320 px.
        public Image LoadCover()
        {
            byte[] data = null;
            try { data = Id3.ReadCover(Path); } catch { }
            Image img = null;
            if (data != null)
                try { using (MemoryStream ms = new MemoryStream(data)) using (Image src = Image.FromStream(ms)) img = Scale(src); } catch { img = null; }
            if (img == null)
            {
                string f = FolderImage(Path);
                if (f != null)
                    try { using (FileStream fs = File.OpenRead(f)) using (Image src = Image.FromStream(fs)) img = Scale(src); } catch { }
            }
            // zuletzt: online gefundenes Cover (MusicBrainz / Cover Art Archive, lokal zwischengespeichert)
            if (img == null && Online != null && Online.CoverFile != null && File.Exists(Online.CoverFile))
                try { using (FileStream fs = File.OpenRead(Online.CoverFile)) using (Image src = Image.FromStream(fs)) img = Scale(src); } catch { }
            return img;
        }

        public static string FolderImage(string path)
        {
            string dir = System.IO.Path.GetDirectoryName(path);
            foreach (string n in FolderImages)
            {
                string f = System.IO.Path.Combine(dir, n);
                if (File.Exists(f)) return f;
            }
            return null;
        }

        // Ergebnis der Online-Suche (nur im UI-Thread gesetzt); OnlineQueued verhindert doppelte Anfragen
        public OnlineInfo Online;
        public bool OnlineQueued;
        public DateTime OnlineRetryAt;   // nach Netzwerkfehler: frühester neuer Versuch
        public int OnlineAttempts;       // Zahl der Fehlversuche (für wachsende Pause)

        static Image Scale(Image src)
        {
            int max = 320;
            double f = Math.Min(1.0, (double)max / Math.Max(src.Width, src.Height));
            int w = Math.Max(1, (int)(src.Width * f)), h = Math.Max(1, (int)(src.Height * f));
            Bitmap b = new Bitmap(w, h);
            using (Graphics g = Graphics.FromImage(b))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(src, 0, 0, w, h);
            }
            return b;
        }

        public string Display
        {
            get { return string.IsNullOrEmpty(Artist) ? Title : Artist + " – " + Title; }
        }

        // Detailinfos werden erst bei Bedarf gelesen (nur aktueller/nächster Titel)
        public TrackDetails Details
        {
            get
            {
                if (details == null)
                {
                    try { details = TrackDetails.Read(Path); }
                    catch { details = new TrackDetails(); }
                }
                return details;
            }
        }

        public static Track FromFile(string path)
        {
            Track t = new Track();
            t.Path = path;
            t.FileName = System.IO.Path.GetFileName(path);
            try { t.Modified = File.GetLastWriteTime(path); } catch { }
            Dictionary<string, string> tags = null;
            long audioStart = 0;
            try { tags = Id3.Read(path, false, out audioStart); } catch { }
            // Länge schon beim Einlesen bestimmen (für die Playlist-Restzeit); liest nur den ersten MPEG-Frame
            try { TrackDetails m = new TrackDetails(); TrackDetails.ReadMpeg(path, audioStart, m); t.Duration = m.Duration; } catch { }
            string title = null, artist = null;
            if (tags != null) { tags.TryGetValue("TIT2", out title); tags.TryGetValue("TPE1", out artist); }
            if (string.IsNullOrEmpty(title))
            {
                string n = Names.CleanFileName(System.IO.Path.GetFileNameWithoutExtension(path));
                int i = n.IndexOf(" - ");
                if (i > 0 && string.IsNullOrEmpty(artist)) { artist = n.Substring(0, i).Trim(); title = n.Substring(i + 3).Trim(); }
                else title = n;
            }
            t.Title = title;
            t.Artist = artist ?? "";
            return t;
        }
    }

    // Bereinigt Interpret/Titel aus Dateinamen und Tags: Tracknummern, YouTube-IDs, "(Official Video)", "Various"
    static class Names
    {
        const RegexOptions I = RegexOptions.IgnoreCase;
        // "1. ", "01 - ", "03) ", "01 " – aber nicht "99 Luftballons" oder "2 Unlimited"
        static readonly Regex TrackNo = new Regex(@"^\s*(\d{1,3}\s*[.)]\s*|\d{1,3}\s*-\s+|0\d\s+)");
        static readonly Regex YtId = new Regex(@"^(.*\S)\s*-([A-Za-z0-9_-]{11})$");
        static readonly Regex Junk = new Regex(
            @"\s*[\(\[][^\)\]]*\b(official|offiziell\w*|video|audio|lyrics?|visuali[sz]er|musikvideo|hd|hq|4k|clip)\b[^\)\]]*[\)\]]", I);
        static readonly Regex Feat = new Regex(@"\s+(feat\.?|ft\.?|featuring|vs\.?|versus)\s+.*$", I);
        static readonly Regex Various = new Regex(
            @"^(various( artists)?|va|v\.a\.|diverse( interpreten)?|verschiedene( interpreten)?|compilation|sampler)$", I);

        public static string StripTrackNo(string s)
        {
            string r = TrackNo.Replace(s, "").Trim();
            return r.Length == 0 ? s.Trim() : r;
        }

        // "Titel-klHwhW8KxFo" → "Titel" (11 Zeichen mit Ziffer, "_" oder mehreren Großbuchstaben)
        public static string StripYoutubeId(string s)
        {
            Match m = YtId.Match(s);
            if (!m.Success) return s;
            string id = m.Groups[2].Value;
            bool looksLikeId = Regex.IsMatch(id, "[0-9_]") || Regex.Matches(id.Substring(1), "[A-Z]").Count >= 2;
            return looksLikeId ? m.Groups[1].Value.Trim() : s;
        }

        public static string CleanFileName(string n) { return StripYoutubeId(StripTrackNo(n)); }

        // Suchbegriffe für MusicBrainz
        public static void SearchTerms(string artistIn, string titleIn, out string artist, out string title)
        {
            artist = StripTrackNo((artistIn ?? "").Trim());
            title = StripYoutubeId((titleIn ?? "").Trim());
            // Sampler: Interpret "Various", Titel "Echter Interpret / Titel" bzw. "Echter Interpret - Titel"
            if (Various.IsMatch(artist))
            {
                int i = title.IndexOf(" / ");
                if (i <= 0) i = title.IndexOf(" - ");
                if (i > 0) { artist = title.Substring(0, i).Trim(); title = title.Substring(i + 3).Trim(); }
                else artist = "";
            }
            title = Junk.Replace(title, "").Replace('_', ' ').Trim();
            artist = Feat.Replace(artist, "").Replace('_', ' ').Trim();
        }
    }

    class TrackDetails
    {
        public string Album, Year, Genre, TrackNo;
        public int Bitrate;          // kbit/s (bei VBR: Durchschnitt)
        public bool Vbr;
        public int SampleRate;       // Hz
        public string Channels;      // Stereo, Joint Stereo, Mono …
        public string Version;       // MPEG-1 Layer III …
        public double Duration;      // Sekunden
        public long FileSize;

        public string FormatLine
        {
            get
            {
                List<string> p = new List<string>();
                if (Bitrate > 0) p.Add(Bitrate + " kbit/s " + (Vbr ? "VBR" : "CBR"));
                if (SampleRate > 0) p.Add((SampleRate / 1000.0).ToString("0.#") + " kHz");
                if (!string.IsNullOrEmpty(Channels)) p.Add(Channels);
                return p.Count == 0 ? "–" : string.Join(" · ", p.ToArray());
            }
        }

        public static TrackDetails Read(string path)
        {
            TrackDetails d = new TrackDetails();
            long audioStart;
            Dictionary<string, string> tags = Id3.Read(path, true, out audioStart);
            string v;
            if (tags.TryGetValue("TALB", out v)) d.Album = v;
            if (tags.TryGetValue("TDRC", out v) || tags.TryGetValue("TYER", out v)) d.Year = v.Length > 4 ? v.Substring(0, 4) : v;
            if (tags.TryGetValue("TCON", out v)) d.Genre = Id3.GenreName(v);
            if (tags.TryGetValue("TRCK", out v)) d.TrackNo = v;
            ReadMpeg(path, audioStart, d);
            return d;
        }

        // Liest den ersten MPEG-Frame (+ Xing/VBRI) ab audioStart: Bitrate, Samplerate, Kanäle, Länge
        public static void ReadMpeg(string path, long audioStart, TrackDetails d)
        {
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                d.FileSize = fs.Length;
                long audioEnd = fs.Length;
                if (fs.Length > 128)
                {
                    byte[] t = new byte[3];
                    fs.Seek(-128, SeekOrigin.End);
                    fs.Read(t, 0, 3);
                    if (t[0] == 'T' && t[1] == 'A' && t[2] == 'G') audioEnd -= 128;
                }
                fs.Seek(audioStart, SeekOrigin.Begin);
                byte[] b = new byte[64 * 1024];
                int n = fs.Read(b, 0, b.Length);
                for (int i = 0; i + 4 < n; i++)
                {
                    if (b[i] != 0xFF || (b[i + 1] & 0xE0) != 0xE0) continue;
                    int verBits = (b[i + 1] >> 3) & 3;     // 3 = MPEG1, 2 = MPEG2, 0 = MPEG2.5
                    int layerBits = (b[i + 1] >> 1) & 3;   // 1 = Layer III
                    int brIdx = (b[i + 2] >> 4) & 15;
                    int srIdx = (b[i + 2] >> 2) & 3;
                    int chMode = (b[i + 3] >> 6) & 3;
                    if (verBits == 1 || layerBits == 0 || brIdx == 0 || brIdx == 15 || srIdx == 3) continue;
                    bool mpeg1 = verBits == 3;
                    int[] br1 = { 0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320 };
                    int[] br2 = { 0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160 };
                    int[] sr = { 44100, 48000, 32000 };
                    int bitrate = layerBits == 1 ? (mpeg1 ? br1[brIdx] : br2[brIdx]) : 0;
                    int samplerate = sr[srIdx] / (mpeg1 ? 1 : verBits == 2 ? 2 : 4);
                    int samplesPerFrame = layerBits == 1 ? (mpeg1 ? 1152 : 576) : 1152;
                    d.Version = (mpeg1 ? "MPEG-1" : verBits == 2 ? "MPEG-2" : "MPEG-2.5") + " Layer " + (layerBits == 1 ? "III" : layerBits == 2 ? "II" : "I");
                    d.SampleRate = samplerate;
                    d.Channels = chMode == 0 ? "Stereo" : chMode == 1 ? "Joint Stereo" : chMode == 2 ? "Dual Channel" : "Mono";
                    d.Bitrate = bitrate;

                    // Xing/Info- oder VBRI-Header im ersten Frame → genaue Länge
                    int sideInfo = mpeg1 ? (chMode == 3 ? 17 : 32) : (chMode == 3 ? 9 : 17);
                    int x = i + 4 + sideInfo;
                    long frames = 0;
                    if (x + 12 <= n && (Id3.Ascii(b, x, 4) == "Xing" || Id3.Ascii(b, x, 4) == "Info"))
                    {
                        d.Vbr = Id3.Ascii(b, x, 4) == "Xing";
                        int flags = (b[x + 4] << 24) | (b[x + 5] << 16) | (b[x + 6] << 8) | b[x + 7];
                        if ((flags & 1) != 0) frames = ((long)b[x + 8] << 24) | ((long)b[x + 9] << 16) | ((long)b[x + 10] << 8) | b[x + 11];
                    }
                    else if (i + 36 + 18 <= n && Id3.Ascii(b, i + 36, 4) == "VBRI")
                    {
                        d.Vbr = true;
                        int y = i + 36 + 14;
                        frames = ((long)b[y] << 24) | ((long)b[y + 1] << 16) | ((long)b[y + 2] << 8) | b[y + 3];
                    }
                    long audioBytes = audioEnd - (audioStart + i);
                    if (frames > 0 && samplerate > 0)
                    {
                        d.Duration = (double)frames * samplesPerFrame / samplerate;
                        if (d.Vbr && d.Duration > 0) d.Bitrate = (int)Math.Round(audioBytes * 8 / d.Duration / 1000);
                    }
                    else if (bitrate > 0) d.Duration = audioBytes * 8.0 / (bitrate * 1000.0);
                    break;
                }
            }
        }
    }

    static class Id3
    {
        // Liest ID3v2 (2.2/2.3/2.4) und ID3v1. Schlüssel sind v2.3-Frame-IDs (TIT2, TPE1, TALB, TYER, TDRC, TCON, TRCK).
        public static Dictionary<string, string> Read(string path, bool all, out long audioStart)
        {
            Dictionary<string, string> tags = new Dictionary<string, string>();
            audioStart = 0;
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                byte[] h = new byte[10];
                if (fs.Read(h, 0, 10) == 10 && h[0] == 'I' && h[1] == 'D' && h[2] == '3')
                {
                    int ver = h[3];
                    int flags = h[5];
                    int fullSize = (h[6] << 21) | (h[7] << 14) | (h[8] << 7) | h[9];
                    audioStart = 10 + fullSize + ((flags & 0x10) != 0 ? 10 : 0);
                    int size = Math.Min(fullSize, 4 * 1024 * 1024);
                    byte[] b = new byte[size];
                    int read = 0, r;
                    while (read < size && (r = fs.Read(b, read, size - read)) > 0) read += r;
                    if ((flags & 0x80) != 0 && ver < 4) b = Unsync(b, read); else if (read < size) Array.Resize(ref b, read);
                    ParseV2(b, ver, flags, tags, all);
                }
                if (fs.Length > 128 + audioStart)
                {
                    byte[] t = new byte[128];
                    fs.Seek(-128, SeekOrigin.End);
                    if (fs.Read(t, 0, 128) == 128 && t[0] == 'T' && t[1] == 'A' && t[2] == 'G')
                    {
                        Encoding enc = Encoding.GetEncoding(1252);
                        AddIfMissing(tags, "TIT2", Clean(enc.GetString(t, 3, 30)));
                        AddIfMissing(tags, "TPE1", Clean(enc.GetString(t, 33, 30)));
                        AddIfMissing(tags, "TALB", Clean(enc.GetString(t, 63, 30)));
                        AddIfMissing(tags, "TYER", Clean(enc.GetString(t, 93, 4)));
                        if (t[127] < Genres.Length) AddIfMissing(tags, "TCON", Genres[t[127]]);
                        if (t[125] == 0 && t[126] != 0) AddIfMissing(tags, "TRCK", t[126].ToString());
                    }
                }
            }
            return tags;
        }

        static void AddIfMissing(Dictionary<string, string> d, string k, string v)
        {
            if (!string.IsNullOrEmpty(v) && !d.ContainsKey(k)) d[k] = v;
        }

        public static string Ascii(byte[] b, int off, int len) { return Encoding.ASCII.GetString(b, off, len); }

        static byte[] Unsync(byte[] b, int len)
        {
            List<byte> o = new List<byte>(len);
            for (int i = 0; i < len; i++)
            {
                o.Add(b[i]);
                if (b[i] == 0xFF && i + 1 < len && b[i + 1] == 0x00) i++;
            }
            return o.ToArray();
        }

        static readonly Dictionary<string, string> V22 = new Dictionary<string, string>
        {
            { "TT2", "TIT2" }, { "TP1", "TPE1" }, { "TAL", "TALB" }, { "TYE", "TYER" }, { "TCO", "TCON" }, { "TRK", "TRCK" }
        };
        static readonly string[] Wanted = { "TIT2", "TPE1", "TALB", "TYER", "TDRC", "TCON", "TRCK" };

        static void ParseV2(byte[] b, int ver, int flags, Dictionary<string, string> tags, bool all)
        {
            ForEachFrame(b, ver, flags, (id, ds, dlen) =>
            {
                if (Array.IndexOf(Wanted, id) >= 0 && !tags.ContainsKey(id))
                {
                    string s = Text(b, ds, dlen);
                    if (!string.IsNullOrEmpty(s)) tags[id] = s;
                }
                return all || !(tags.ContainsKey("TIT2") && tags.ContainsKey("TPE1"));
            });
        }

        // Eingebettetes Cover (APIC bzw. PIC bei ID3v2.2). Bevorzugt das Front-Cover (Typ 3).
        public static byte[] ReadCover(string path)
        {
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                byte[] h = new byte[10];
                if (fs.Read(h, 0, 10) != 10 || h[0] != 'I' || h[1] != 'D' || h[2] != '3') return null;
                int ver = h[3], flags = h[5];
                int size = Math.Min((h[6] << 21) | (h[7] << 14) | (h[8] << 7) | h[9], 16 * 1024 * 1024);
                byte[] b = new byte[size];
                int read = 0, r;
                while (read < size && (r = fs.Read(b, read, size - read)) > 0) read += r;
                if ((flags & 0x80) != 0 && ver < 4) b = Unsync(b, read); else if (read < size) Array.Resize(ref b, read);
                byte[] best = null; bool bestIsFront = false;
                ForEachFrame(b, ver, flags, (id, ds, dlen) =>
                {
                    if (id != "APIC" && id != "PIC") return true;
                    int end = ds + dlen, q = ds;
                    int enc = b[q++];
                    if (id == "PIC") q += 3;                                    // Bildformat, 3 Zeichen
                    else { while (q < end && b[q] != 0) q++; q++; }             // MIME-Typ
                    if (q >= end) return true;
                    int picType = b[q++];
                    if (enc == 1 || enc == 2) { while (q + 1 < end && !(b[q] == 0 && b[q + 1] == 0)) q += 2; q += 2; }
                    else { while (q < end && b[q] != 0) q++; q++; }            // Beschreibung
                    if (q >= end) return true;
                    if (best == null || (picType == 3 && !bestIsFront))
                    {
                        best = new byte[end - q];
                        Buffer.BlockCopy(b, q, best, 0, best.Length);
                        bestIsFront = picType == 3;
                    }
                    return !bestIsFront;
                });
                return best;
            }
        }

        // Läuft über alle Frames eines ID3v2-Tags; callback(id, datenStart, datenLänge) → false bricht ab
        static void ForEachFrame(byte[] b, int ver, int flags, Func<string, int, int, bool> callback)
        {
            int p = 0;
            if ((flags & 0x40) != 0 && ver >= 3 && b.Length >= 4)
            {
                if (ver == 3) p = 4 + ((b[0] << 24) | (b[1] << 16) | (b[2] << 8) | b[3]);
                else p = (b[0] << 21) | (b[1] << 14) | (b[2] << 7) | b[3];
            }
            int hdr = ver == 2 ? 6 : 10;
            while (p + hdr <= b.Length)
            {
                if (b[p] == 0) break;
                string id; int fsz; int fflags = 0;
                if (ver == 2)
                {
                    id = Ascii(b, p, 3);
                    fsz = (b[p + 3] << 16) | (b[p + 4] << 8) | b[p + 5];
                    string mapped;
                    if (V22.TryGetValue(id, out mapped)) id = mapped;
                }
                else
                {
                    id = Ascii(b, p, 4);
                    if (ver == 4) fsz = (b[p + 4] << 21) | (b[p + 5] << 14) | (b[p + 6] << 7) | b[p + 7];
                    else fsz = (b[p + 4] << 24) | (b[p + 5] << 16) | (b[p + 6] << 8) | b[p + 7];
                    fflags = b[p + 9];
                }
                int ds = p + hdr;
                if (fsz <= 0 || ds + fsz > b.Length) break;
                int dlen = fsz;
                if (ver == 4 && (fflags & 0x01) != 0) { ds += 4; dlen -= 4; }
                if (dlen > 0 && !callback(id, ds, dlen)) return;
                p = p + hdr + fsz;
            }
        }

        static string Text(byte[] b, int off, int len)
        {
            int enc = b[off];
            off++; len--;
            if (len <= 0) return null;
            string s;
            switch (enc)
            {
                case 1:
                    if (len >= 2 && b[off] == 0xFE && b[off + 1] == 0xFF) s = Encoding.BigEndianUnicode.GetString(b, off + 2, (len - 2) & ~1);
                    else if (len >= 2 && b[off] == 0xFF && b[off + 1] == 0xFE) s = Encoding.Unicode.GetString(b, off + 2, (len - 2) & ~1);
                    else s = Encoding.Unicode.GetString(b, off, len & ~1);
                    break;
                case 2: s = Encoding.BigEndianUnicode.GetString(b, off, len & ~1); break;
                case 3: s = Encoding.UTF8.GetString(b, off, len); break;
                default: s = Encoding.GetEncoding(1252).GetString(b, off, len); break;
            }
            return Clean(s);
        }

        static string Clean(string s)
        {
            if (s == null) return null;
            int z = s.IndexOf('\0');
            if (z >= 0) s = s.Substring(0, z);
            s = s.Trim();
            return s.Length == 0 ? null : s;
        }

        // "(17)", "17" oder "(17)Rock" → "Rock"
        public static string GenreName(string g)
        {
            System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(g, @"^\(?(\d+)\)?(.*)$");
            if (m.Success)
            {
                if (m.Groups[2].Value.Trim().Length > 0) return m.Groups[2].Value.Trim();
                int i = int.Parse(m.Groups[1].Value);
                return i < Genres.Length ? Genres[i] : g;
            }
            return g;
        }

        public static readonly string[] Genres = {
            "Blues","Classic Rock","Country","Dance","Disco","Funk","Grunge","Hip-Hop","Jazz","Metal","New Age","Oldies","Other","Pop","R&B","Rap",
            "Reggae","Rock","Techno","Industrial","Alternative","Ska","Death Metal","Pranks","Soundtrack","Euro-Techno","Ambient","Trip-Hop","Vocal",
            "Jazz+Funk","Fusion","Trance","Classical","Instrumental","Acid","House","Game","Sound Clip","Gospel","Noise","Alternative Rock","Bass",
            "Soul","Punk","Space","Meditative","Instrumental Pop","Instrumental Rock","Ethnic","Gothic","Darkwave","Techno-Industrial","Electronic",
            "Pop-Folk","Eurodance","Dream","Southern Rock","Comedy","Cult","Gangsta","Top 40","Christian Rap","Pop/Funk","Jungle","Native American",
            "Cabaret","New Wave","Psychedelic","Rave","Showtunes","Trailer","Lo-Fi","Tribal","Acid Punk","Acid Jazz","Polka","Retro","Musical",
            "Rock & Roll","Hard Rock" };
    }

    // ------------------------------------------------------------------ Abspiel-Deck (WMP-COM)
    class Deck
    {
        dynamic p;
        public Track Track;
        public bool Started, HasPlayed;
        public DateTime StartRequested;

        public Deck()
        {
            p = Activator.CreateInstance(Type.GetTypeFromProgID("WMPlayer.OCX"));
            p.uiMode = "invisible";
            p.settings.autoStart = false;
            p.settings.volume = 0;
        }

        public void Load(Track t)
        {
            Track = t; Started = false; HasPlayed = false;
            try { p.controls.stop(); } catch { }
            p.URL = t.Path;
        }

        public void Play() { p.controls.play(); Started = true; StartRequested = DateTime.Now; }
        public void Pause() { try { p.controls.pause(); } catch { } }

        public void Stop()
        {
            try { p.controls.stop(); } catch { }
            Started = false; HasPlayed = false;
        }

        public void Unload()
        {
            Stop();
            try { p.close(); } catch { }
            Track = null;
        }

        public int State
        {
            get
            {
                try
                {
                    int s = (int)p.playState;
                    if (s == 3) HasPlayed = true;
                    return s;
                }
                catch { return 0; }
            }
        }

        public double Position
        {
            get { try { return (double)p.controls.currentPosition; } catch { return 0; } }
            set { try { p.controls.currentPosition = value; } catch { } }
        }

        public double Duration
        {
            get
            {
                try
                {
                    dynamic m = p.currentMedia;
                    if (m == null) return 0;
                    return (double)m.duration;
                }
                catch { return 0; }
            }
        }

        int lastVol = -1;
        public string Name = "";                                       // "A" oder "B" (für die Mischpult-Anzeige)
        public int CurrentVolume { get { return Math.Max(0, lastVol); } }
        public int Volume
        {
            set
            {
                int v = Math.Max(0, Math.Min(100, value));
                if (v == lastVol) return;
                lastVol = v;
                try { p.settings.volume = v; } catch { }
            }
        }

        public void Dispose()
        {
            try { p.controls.stop(); p.close(); Marshal.FinalReleaseComObject(p); } catch { }
        }
    }

    // ------------------------------------------------------------------ Fortschrittsbalken
    class SeekBar : Control
    {
        public double Maximum, Value;
        public double FadeOutStart = -1;   // ab hier blendet der Titel in den nächsten über (blau markiert)
        public double FadeInEnd = 0;       // bis hier lief die Überblendung vom vorherigen Titel (pink markiert)
        bool drag; double dragVal;
        public Action<double> SeekRequested;
        public Color BarColor = Color.FromArgb(60, 60, 75), FillColor = Color.FromArgb(255, 80, 140);

        public SeekBar()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.ResizeRedraw | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
            Cursor = Cursors.Hand;
            Height = 20;
        }

        public bool Dragging { get { return drag; } }

        double ValFromX(int x)
        {
            if (Maximum <= 0) return 0;
            double f = (double)(x - 6) / Math.Max(1, Width - 12);
            return Math.Max(0, Math.Min(1, f)) * Maximum;
        }

        protected override void OnMouseDown(MouseEventArgs e) { if (Maximum > 0) { drag = true; dragVal = ValFromX(e.X); Invalidate(); } }
        protected override void OnMouseMove(MouseEventArgs e) { if (drag) { dragVal = ValFromX(e.X); Invalidate(); } }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (!drag) return;
            drag = false;
            if (SeekRequested != null) SeekRequested(dragVal);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : BackColor);
            int y = Height / 2 - 3, w = Width - 12;
            using (SolidBrush b = new SolidBrush(BarColor)) g.FillRectangle(b, 6, y, w, 6);
            // Überblend-Zonen: Anfang (vom vorherigen Titel, pink) und Ende (in den nächsten Titel, blau)
            if (Maximum > 0)
            {
                if (FadeInEnd > 0.2)
                {
                    float x1 = 6 + w * (float)Math.Min(1, FadeInEnd / Maximum);
                    using (SolidBrush zb = new SolidBrush(Color.FromArgb(70, FillColor))) g.FillRectangle(zb, 6, y - 4, x1 - 6, 14);
                    using (Pen zp = new Pen(FillColor, 2)) g.DrawLine(zp, x1, y - 5, x1, y + 11);
                }
                if (FadeOutStart >= 0 && FadeOutStart < Maximum)
                {
                    float x0 = 6 + w * (float)(FadeOutStart / Maximum);
                    using (SolidBrush zb = new SolidBrush(Color.FromArgb(80, MainForm.NextBlue))) g.FillRectangle(zb, x0, y - 4, 6 + w - x0, 14);
                    using (Pen zp = new Pen(MainForm.NextBlue, 2)) g.DrawLine(zp, x0, y - 5, x0, y + 11);
                }
            }
            double v = drag ? dragVal : Value;
            float f = Maximum > 0 ? (float)Math.Max(0, Math.Min(1, v / Maximum)) : 0;
            using (SolidBrush b = new SolidBrush(FillColor))
            {
                g.FillRectangle(b, 6, y, w * f, 6);
                if (Maximum > 0) g.FillEllipse(b, 6 + w * f - 7, Height / 2 - 7, 14, 14);
            }
        }
    }

    // ------------------------------------------------------------------ Pegel der Audioausgabe (Windows Core Audio)
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumeratorCom { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioMeterInformation
    {
        [PreserveSig] int GetPeakValue(out float peak);
        [PreserveSig] int GetMeteringChannelCount(out int count);
        [PreserveSig] int GetChannelsPeakValues(int count, [Out, MarshalAs(UnmanagedType.LPArray)] float[] peaks);
    }

    // Liest den Spitzenpegel des Standard-Ausgabegeräts. Fehlt Core Audio, liefert es einfach 0.
    class AudioMeter
    {
        IAudioMeterInformation meter;
        DateTime lastAcquire = DateTime.MinValue;
        float[] buf = new float[8];

        void Acquire()
        {
            lastAcquire = DateTime.Now;
            meter = null;
            try
            {
                IMMDeviceEnumerator en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
                IMMDevice dev;
                if (en.GetDefaultAudioEndpoint(0 /*eRender*/, 1 /*eMultimedia*/, out dev) != 0 || dev == null) return;
                Guid iid = typeof(IAudioMeterInformation).GUID;
                object o;
                if (dev.Activate(ref iid, 23 /*CLSCTX_ALL*/, IntPtr.Zero, out o) == 0) meter = o as IAudioMeterInformation;
            }
            catch { meter = null; }
        }

        // Liefert linken/rechten Spitzenpegel 0..1
        public void Read(out float left, out float right)
        {
            left = right = 0;
            // Standardgerät kann gewechselt werden (z. B. Kopfhörer) → regelmäßig neu holen
            if (meter == null || (DateTime.Now - lastAcquire).TotalSeconds > 3) Acquire();
            if (meter == null) return;
            try
            {
                int n;
                if (meter.GetMeteringChannelCount(out n) == 0 && n >= 1 && n <= buf.Length && meter.GetChannelsPeakValues(n, buf) == 0)
                {
                    left = buf[0];
                    right = n >= 2 ? buf[1] : buf[0];
                }
                else
                {
                    float p;
                    if (meter.GetPeakValue(out p) == 0) left = right = p;
                }
            }
            catch { meter = null; }
        }
    }

    // ------------------------------------------------------------------ Visualisierung: Wellenform + Pegel
    class Visualizer : Control
    {
        const int BarW = 4, Gap = 2, MeterW = 46;
        float[] hist = new float[600];
        int head;                          // Ringpuffer, head = nächste Schreibposition
        float lvlL, lvlR, peakL, peakR;    // Anzeige 0..1 (dB-skaliert)
        DateTime peakTimeL, peakTimeR;

        public Visualizer()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.ResizeRedraw | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        // Pegel (linear 0..1) → Anzeige 0..1 über 48 dB Dynamik
        static float Db(float v)
        {
            if (v <= 0.0001f) return 0;
            float db = 20f * (float)Math.Log10(v);
            return Math.Max(0, Math.Min(1, (db + 48f) / 48f));
        }

        public void Push(float left, float right)
        {
            float l = Db(left), r = Db(right);
            // Wellenform mit mehr Kontrast: leise Stellen deutlich niedriger als laute
            hist[head] = (float)Math.Pow(Math.Max(l, r), 1.6);
            head = (head + 1) % hist.Length;
            // Pegelbalken: schnell hoch, langsam runter
            lvlL = l > lvlL ? l : Math.Max(l, lvlL - 0.035f);
            lvlR = r > lvlR ? r : Math.Max(r, lvlR - 0.035f);
            DateTime now = DateTime.Now;
            if (lvlL >= peakL || (now - peakTimeL).TotalMilliseconds > 1200) { peakL = lvlL; peakTimeL = now; }
            if (lvlR >= peakR || (now - peakTimeR).TotalMilliseconds > 1200) { peakR = lvlR; peakTimeR = now; }
            Invalidate();
        }

        static readonly Color[] Rainbow = {
            Color.FromArgb(255, 214, 0), Color.FromArgb(255, 140, 0), Color.FromArgb(255, 60, 120),
            Color.FromArgb(220, 40, 200), Color.FromArgb(140, 60, 255), Color.FromArgb(90, 80, 255), Color.FromArgb(230, 30, 90) };

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            int waveW = Width - MeterW - 16;
            if (waveW < 20 || Height < 10) return;
            float mid = Height / 2f;
            float maxH = Height / 2f - 4;

            // Wellenform: neueste Werte rechts, gespiegelt um die Mittellinie
            int bars = waveW / (BarW + Gap);
            // Auto-Skalierung auf den lautesten sichtbaren Wert → Form bleibt bei jeder Lautstärke gut sichtbar
            float top = 0.25f;
            for (int i = 0; i < bars; i++) top = Math.Max(top, hist[(head - bars + i + hist.Length * 2) % hist.Length]);
            using (GraphicsPath path = new GraphicsPath())
            {
                for (int i = 0; i < bars; i++)
                {
                    int idx = (head - bars + i + hist.Length * 2) % hist.Length;
                    float v = hist[idx] / top;
                    float h = Math.Max(1.5f, v * maxH);
                    path.AddRectangle(new RectangleF(i * (BarW + Gap), mid - h, BarW, h * 2));
                }
                using (LinearGradientBrush br = new LinearGradientBrush(new Rectangle(0, 0, waveW, Height), Color.White, Color.White, 0f))
                {
                    ColorBlend cb = new ColorBlend(Rainbow.Length);
                    cb.Colors = Rainbow;
                    for (int i = 0; i < Rainbow.Length; i++) cb.Positions[i] = (float)i / (Rainbow.Length - 1);
                    br.InterpolationColors = cb;
                    g.FillPath(br, path);
                }
            }

            // Pegelanzeige L/R mit Spitzenwert-Haltung
            int x0 = Width - MeterW;
            DrawMeter(g, x0, lvlL, peakL);
            DrawMeter(g, x0 + MeterW / 2, lvlR, peakR);
            using (Brush b = new SolidBrush(Color.FromArgb(150, 150, 165)))
            using (Font f = new Font("Segoe UI", 7f, FontStyle.Bold))
            {
                g.DrawString("L", f, b, x0 + 4, Height - 13);
                g.DrawString("R", f, b, x0 + MeterW / 2 + 4, Height - 13);
            }
        }

        void DrawMeter(Graphics g, int x, float lvl, float peak)
        {
            int w = MeterW / 2 - 6, top = 4, bottom = Height - 15, segH = 4, segGap = 2;
            int segs = Math.Max(1, (bottom - top + segGap) / (segH + segGap));
            int lit = (int)Math.Round(lvl * segs);
            int pk = (int)Math.Round(peak * segs) - 1;
            for (int s = 0; s < segs; s++)
            {
                int y = bottom - (s + 1) * (segH + segGap) + segGap;
                float f = (float)s / segs;
                Color c = f > 0.85f ? Color.FromArgb(255, 60, 90) : f > 0.65f ? Color.FromArgb(255, 190, 0) : Color.FromArgb(60, 220, 120);
                if (s >= lit && s != pk) c = Color.FromArgb(45, 45, 58);
                using (SolidBrush b = new SolidBrush(c)) g.FillRectangle(b, x, y, w, segH);
            }
        }
    }

    // ------------------------------------------------------------------ Crossfader im Mischpult-Look
    // Zeigt die beiden internen Abspiel-Decks A und B. Der Regler steht beim laufenden Deck und
    // wandert während der Überblendung zum anderen – wie ein DJ den Crossfader schiebt.
    class Crossfader : Control
    {
        public const int Idle = 0, Playing = 1, Cued = 2, FadingOut = 3;
        string titleA = "", titleB = "", status = "";
        int roleA, roleB;
        float knob, volA, volB;
        string lastKey;
        static readonly Color Pink = Color.FromArgb(255, 80, 140), Dim = Color.FromArgb(110, 110, 128), Fg = Color.FromArgb(235, 235, 240),
            Plate = Color.FromArgb(27, 27, 36), Edge = Color.FromArgb(62, 62, 78), Slot = Color.FromArgb(12, 12, 16), Led = Color.FromArgb(44, 44, 56);
        Font fBadge = new Font("Segoe UI", 9f, FontStyle.Bold), fTitle = new Font("Segoe UI", 8.25f), fCap = new Font("Segoe UI", 6.75f, FontStyle.Bold);

        public Crossfader()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.ResizeRedraw | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        public void SetState(string a, int rA, float vA, string b, int rB, float vB, float knobPos, string statusText)
        {
            titleA = a ?? ""; titleB = b ?? ""; roleA = rA; roleB = rB; volA = vA; volB = vB;
            knob = Math.Max(0, Math.Min(1, knobPos)); status = statusText ?? "";
            string key = titleA + "|" + titleB + "|" + rA + rB + "|" + (int)(vA * 20) + "/" + (int)(vB * 20) + "|" + (int)(knob * 300) + "|" + status;
            if (key != lastKey) { lastKey = key; Invalidate(); }
        }

        static Color RoleColor(int role)
        {
            return role == Playing ? Pink : role == Cued ? MainForm.NextBlue : role == FadingOut ? Color.FromArgb(170, 255, 80, 140) : Dim;
        }

        static GraphicsPath Rounded(RectangleF r, float rad)
        {
            GraphicsPath p = new GraphicsPath();
            float d = rad * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        void DeckSide(Graphics g, bool left, string name, string title, int role, float vol, float zoneX, float zoneW)
        {
            Color c = RoleColor(role);
            // Deck-Buchstabe in einem runden Badge
            float bx = left ? zoneX : zoneX + zoneW - 22;
            RectangleF badge = new RectangleF(bx, 6, 22, 22);
            using (SolidBrush bb = new SolidBrush(role == Idle ? Led : c)) g.FillEllipse(bb, badge);
            TextRenderer.DrawText(g, name, fBadge, Rectangle.Round(badge), role == Idle ? Dim : Color.White,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            // Titel neben dem Badge
            float tx = left ? bx + 27 : zoneX, tw = zoneW - 27;
            string label = role == Playing ? "LÄUFT" : role == Cued ? "BEREIT" : role == FadingOut ? "AUS" : "LEER";
            TextRenderer.DrawText(g, label, fCap, new Rectangle((int)tx, 4, (int)tw, 12), c,
                TextFormatFlags.NoPrefix | (left ? TextFormatFlags.Left : TextFormatFlags.Right));
            TextRenderer.DrawText(g, string.IsNullOrEmpty(title) ? "–" : title, fTitle, new Rectangle((int)tx, 16, (int)tw, 16), role == Idle ? Dim : Fg,
                TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | (left ? TextFormatFlags.Left : TextFormatFlags.Right));
            // LED-Kette mit der aktuellen Deck-Lautstärke
            int segs = 12; float segW = (zoneW - (segs - 1) * 2f) / segs;
            int lit = (int)Math.Round(vol * segs);
            for (int i = 0; i < segs; i++)
            {
                int idx = left ? i : segs - 1 - i;     // Pegel wächst jeweils zur Mitte hin
                float x = zoneX + i * (segW + 2);
                Color lc = idx < lit ? (idx >= segs - 2 ? Color.FromArgb(255, 190, 0) : c) : Led;
                using (SolidBrush lb = new SolidBrush(lc)) g.FillRectangle(lb, x, 37, segW, 5);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;

            // Frontplatte
            RectangleF plate = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (GraphicsPath pp = Rounded(plate, 6))
            {
                using (LinearGradientBrush pb = new LinearGradientBrush(plate, Color.FromArgb(34, 34, 46), Plate, 90f)) g.FillPath(pb, pp);
                using (Pen ep = new Pen(Edge)) g.DrawPath(ep, pp);
            }

            float pad = 10, mid = Math.Max(104, Width * 0.30f);
            float side = (Width - mid - pad * 4) / 2f;
            DeckSide(g, true, "A", titleA, roleA, volA, pad, side);
            DeckSide(g, false, "B", titleB, roleB, volB, Width - pad - side, side);

            // Fader-Bereich in der Mitte
            float fx = pad * 2 + side, fw = mid;
            TextRenderer.DrawText(g, "CROSSFADER", fCap, new Rectangle((int)fx, 3, (int)fw, 12), Dim, TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix);
            float slotY = 26, slotX0 = fx + 10, slotX1 = fx + fw - 10;
            // Skala
            using (Pen tp = new Pen(Color.FromArgb(80, 80, 98)))
                for (int i = 0; i <= 10; i++)
                {
                    float x = slotX0 + (slotX1 - slotX0) * i / 10f;
                    float len = (i == 0 || i == 5 || i == 10) ? 6 : 3;
                    g.DrawLine(tp, x, slotY - 9, x, slotY - 9 + len);
                    g.DrawLine(tp, x, slotY + 9 - len, x, slotY + 9);
                }
            // Schlitz
            using (GraphicsPath sp = Rounded(new RectangleF(slotX0 - 3, slotY - 2.5f, slotX1 - slotX0 + 6, 5), 2.5f))
            using (SolidBrush sb = new SolidBrush(Slot)) g.FillPath(sb, sp);
            // gefahrener Weg in Verlaufsfarbe A → B
            float kx = slotX0 + (slotX1 - slotX0) * knob;
            // Reglerknopf (Fader-Kappe mit Griffrillen)
            RectangleF cap = new RectangleF(kx - 8, slotY - 13, 16, 26);
            using (GraphicsPath cp = Rounded(cap, 3))
            {
                using (SolidBrush sh = new SolidBrush(Color.FromArgb(90, 0, 0, 0))) g.FillPath(sh, Rounded(new RectangleF(cap.X + 1.5f, cap.Y + 2, cap.Width, cap.Height), 3));
                using (LinearGradientBrush kb = new LinearGradientBrush(cap, Color.FromArgb(225, 225, 232), Color.FromArgb(120, 120, 132), 90f)) g.FillPath(kb, cp);
                using (Pen kp = new Pen(Color.FromArgb(60, 60, 70))) g.DrawPath(kp, cp);
            }
            Color line = knob < 0.02f || knob > 0.98f ? RoleColor(knob < 0.5f ? roleA : roleB) : Pink;
            using (Pen lp = new Pen(line, 2f)) g.DrawLine(lp, kx, cap.Y + 4, kx, cap.Bottom - 4);
            using (Pen gp = new Pen(Color.FromArgb(150, 255, 255, 255)))
            {
                g.DrawLine(gp, cap.X + 3, cap.Y + 6, cap.X + 5, cap.Y + 6);
                g.DrawLine(gp, cap.Right - 5, cap.Bottom - 6, cap.Right - 3, cap.Bottom - 6);
            }
            TextRenderer.DrawText(g, status, fCap, new Rectangle((int)fx - 6, (int)Height - 14, (int)fw + 12, 12), status.StartsWith("ÜBER") ? Pink : Dim,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix);
        }
    }

    // ------------------------------------------------------------------ Online: Album + Cover von MusicBrainz / Cover Art Archive
    class OnlineInfo
    {
        public string Album, Year, CoverFile;
    }

    // Sucht Album und Cover erst, wenn ein Titel läuft oder als Nächstes dran ist – nicht beim Einlesen.
    // Ein Hintergrund-Thread arbeitet die Anfragen nacheinander ab und hält die MusicBrainz-Regel
    // (höchstens 1 Anfrage pro Sekunde) ein. Ergebnisse – auch "nichts gefunden" – werden in
    // %LOCALAPPDATA%\PartyPlayer\Online zwischengespeichert, damit jeder Titel nur einmal abgefragt wird.
    static class OnlineLookup
    {
        public static bool Enabled = true;
        static readonly List<Track> pending = new List<Track>();
        static readonly AutoResetEvent signal = new AutoResetEvent(false);
        static Thread worker;
        static Control owner;
        static Action<Track> found;
        static DateTime nextMb = DateTime.MinValue;
        static string cacheDir;
        const int MissRetryDays = 30;

        static string UserAgent
        {
            get
            {
                Version v = typeof(OnlineLookup).Assembly.GetName().Version;
                return "PartyPlayerW11/" + v.Major + "." + v.Minor + "." + v.Build + " ( " + AboutForm.Website + " )";
            }
        }

        public static void Init(Control ui, Action<Track> onFound)
        {
            owner = ui; found = onFound;
            try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; } catch { }   // TLS 1.2
            cacheDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Path.Combine("PartyPlayer", "Online"));
            worker = new Thread(Run) { IsBackground = true, Name = "OnlineLookup", Priority = ThreadPriority.BelowNormal };
            worker.Start();
        }

        // Aus dem UI-Thread: Titel vormerken. Der laufende Titel kommt vor den nächsten.
        public static void Request(Track t, bool urgent)
        {
            if (t == null || !Enabled || worker == null) return;
            lock (pending)
            {
                if (!t.OnlineQueued && DateTime.UtcNow < t.OnlineRetryAt) return;
                if (t.OnlineQueued)
                {
                    if (urgent && pending.Remove(t)) pending.Insert(0, t);
                    return;
                }
                t.OnlineQueued = true;
                if (urgent) pending.Insert(0, t); else pending.Add(t);
            }
            signal.Set();
        }

        static void Run()
        {
            while (true)
            {
                Track t = null;
                lock (pending) if (pending.Count > 0) { t = pending[0]; pending.RemoveAt(0); }
                if (t == null) { signal.WaitOne(); continue; }
                OnlineInfo info = null;
                bool retry = false;
                working = t;
                try { info = Lookup(t, out retry); } catch (Exception ex) { Log("Fehler " + t.Title + ": " + ex.Message); }
                working = null;
                if (retry)
                {
                    // MusicBrainz ist oft nur kurz überlastet (503): schnell neu versuchen, mit wachsender Pause 10 s, 20 s, 40 s, max. 60 s
                    int wait = Math.Min(60, 10 << Math.Min(t.OnlineAttempts, 3));
                    t.OnlineAttempts++;
                    Log("  → erneuter Versuch in " + wait + " s");
                    try { owner.BeginInvoke((Action)delegate { t.OnlineQueued = false; t.OnlineRetryAt = DateTime.UtcNow.AddSeconds(wait); }); } catch { }
                }
                else if (info != null) Publish(t, info);
            }
        }

        // Ergebnis an die Oberfläche geben (im UI-Thread)
        static void Publish(Track t, OnlineInfo info)
        {
            try { owner.BeginInvoke((Action)delegate { t.Online = info; if (found != null) found(t); }); } catch { }
        }

        static Track working;   // Titel, den der Hintergrund-Thread gerade nachschlägt
        static string lastError = "";

        // Protokoll in %LOCALAPPDATA%\PartyPlayer\Online\lookup.log (max. ~256 KB, danach lookup.old.log)
        static void Log(string line)
        {
            try
            {
                Directory.CreateDirectory(cacheDir);
                string f = Path.Combine(cacheDir, "lookup.log");
                if (File.Exists(f) && new FileInfo(f).Length > 256 * 1024)
                {
                    string old = Path.Combine(cacheDir, "lookup.old.log");
                    if (File.Exists(old)) File.Delete(old);
                    File.Move(f, old);
                }
                File.AppendAllText(f, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + line + Environment.NewLine, Encoding.UTF8);
            }
            catch { }
        }


        static OnlineInfo Lookup(Track t, out bool networkError)
        {
            networkError = false;
            if (string.IsNullOrEmpty(t.Artist) || string.IsNullOrEmpty(t.Title)) return null;   // nur Titel ist zu ungenau
            // Nur nachschlagen, wenn wirklich etwas fehlt: Cover oder Album
            bool hasCover = Track.FolderImage(t.Path) != null;
            if (!hasCover) try { hasCover = Id3.ReadCover(t.Path) != null; } catch { }
            bool hasAlbum = false;
            try
            {
                long s; string a;
                hasAlbum = Id3.Read(t.Path, true, out s).TryGetValue("TALB", out a) && !string.IsNullOrEmpty(a);
            }
            catch { }
            if (hasCover && hasAlbum) return null;

            string artist, title;
            Names.SearchTerms(t.Artist, t.Title, out artist, out title);
            if (artist.Length == 0 || title.Length == 0) return null;
            string key = Hash(artist.ToLowerInvariant() + "\n" + title.ToLowerInvariant());
            string meta = Path.Combine(cacheDir, key + ".txt"), img = Path.Combine(cacheDir, key + ".img");
            OnlineInfo info = LoadCache(meta, img);
            if (info != null) return info.Album == null && info.CoverFile == null ? null : info;

            // 1. bereinigt  2. ohne Klammerzusätze/feat.  3. Interpret und Titel vertauscht (Dateiname "Titel - Interpret")
            Stopwatch sw = Stopwatch.StartNew();
            Log("Suche: " + artist + " – " + title + (t.OnlineAttempts > 0 ? "  (Versuch " + (t.OnlineAttempts + 1) + ")" : ""));
            string shortTitle = SimplifyTitle(title), shortArtist = SimplifyTitle(artist);
            info = Search(artist, title, t.Duration, img, out networkError);
            if (info == null && !networkError && shortTitle != title)
                info = Search(artist, shortTitle, t.Duration, img, out networkError);
            if (info == null && !networkError)
                info = Search(shortTitle, shortArtist, t.Duration, img, out networkError);
            // 4./5. lockere Suche ohne Phrase (findet z. B. "Over the Rainbow / Simple Gifts"), nur bei exakt passendem Titel und Interpret
            if (info == null && !networkError)
                info = Search(artist, shortTitle, t.Duration, img, out networkError, true);
            if (info == null && !networkError)
                info = Search(shortTitle, shortArtist, t.Duration, img, out networkError, true);
            if (networkError)   // nicht cachen – später erneut versuchen
            {
                Log("  → MusicBrainz nicht erreichbar (" + lastError + ") nach " + sw.ElapsedMilliseconds + " ms");
                return null;
            }
            SaveCache(meta, info);
            Log(info == null ? "  → nichts gefunden (" + sw.ElapsedMilliseconds + " ms)"
                : "  → " + info.Album + (info.Year != null ? " (" + info.Year + ")" : "") + (info.CoverFile != null ? ", mit Cover" : ", ohne Cover") + " (" + sw.ElapsedMilliseconds + " ms)");
            return info;
        }

        // "Song (Radio Edit) [Remastered] feat. X" → "Song"
        static string SimplifyTitle(string title)
        {
            string s = System.Text.RegularExpressions.Regex.Replace(title, @"\s*[\(\[][^\)\]]*[\)\]]", "");
            s = System.Text.RegularExpressions.Regex.Replace(s, @"\s+(feat\.?|ft\.?|featuring)\s+.*$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            s = s.Trim();
            return s.Length == 0 ? title : s;
        }

        class Candidate { public string ReleaseId, GroupId, Album, Year; public int Score; }

        static OnlineInfo Search(string artist, string title, double duration, string imgFile, out bool networkError)
        {
            return Search(artist, title, duration, imgFile, out networkError, false);
        }

        static OnlineInfo Search(string artist, string title, double duration, string imgFile, out bool networkError, bool loose)
        {
            networkError = false;
            string q = loose
                ? "recording:(" + Terms(title) + ") AND artist:(" + Terms(artist) + ")"
                : "recording:\"" + Esc(title) + "\" AND artist:\"" + Esc(artist) + "\"";
            string wantArtist = Norm(artist);
            string url = "https://musicbrainz.org/ws/2/recording?fmt=json&limit=25&query=" + Uri.EscapeDataString(q);
            byte[] data = Get(url, true, out networkError);
            if (data == null) return null;

            object root = new System.Web.Script.Serialization.JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 }
                .DeserializeObject(Encoding.UTF8.GetString(data));
            List<Candidate> cands = new List<Candidate>();
            string wantTitle = Norm(title);
            bool wantVariant = VariantWords.IsMatch(title);
            foreach (object rec in Arr(Field(root, "recordings")))
            {
                if (ToInt(Field(rec, "score")) < 85) continue;
                // Aufnahme bewerten: gleicher Titel und gleiche Länge wie die MP3, keine Remix-/Live-Version
                string recTitle = Field(rec, "title") as string ?? "";
                if (loose)
                {
                    // lockere Suche liefert auch Fremdtreffer: Titel muss gleich sein, Interpret im Artist-Credit vorkommen
                    StringBuilder credit = new StringBuilder();
                    foreach (object ac in Arr(Field(rec, "artist-credit"))) credit.Append(Field(ac, "name") as string).Append(' ');
                    if (Norm(recTitle) != wantTitle || wantArtist.Length == 0 || !Norm(credit.ToString()).Contains(wantArtist)) continue;
                }
                int recScore = 0;
                if (Norm(recTitle) == wantTitle) recScore += 6;
                if (!wantVariant && VariantWords.IsMatch(recTitle)) recScore -= 6;
                double len = ToInt(Field(rec, "length")) / 1000.0;
                if (duration > 0 && len > 0) recScore += Math.Abs(len - duration) <= 4 ? 4 : Math.Abs(len - duration) <= 12 ? 2 : 0;
                foreach (object rel in Arr(Field(rec, "releases")))
                {
                    object rg = Field(rel, "release-group");
                    Candidate c = new Candidate
                    {
                        ReleaseId = Field(rel, "id") as string,
                        GroupId = Field(rg, "id") as string,
                        Album = Field(rel, "title") as string,
                        Year = Field(rel, "date") as string,
                        Score = recScore
                    };
                    if (c.ReleaseId == null || string.IsNullOrEmpty(c.Album)) continue;
                    if (c.Year != null && c.Year.Length > 4) c.Year = c.Year.Substring(0, 4);
                    // Bevorzugt: offizielles Studioalbum statt Sampler/Single/Bootleg
                    if ((Field(rel, "status") as string) == "Official") c.Score += 4;
                    if ((Field(rg, "primary-type") as string) == "Album") c.Score += 3;
                    if (Arr(Field(rg, "secondary-types")).Length == 0) c.Score += 2;
                    if (!string.IsNullOrEmpty(c.Year)) c.Score += 1;
                    cands.Add(c);
                }
            }
            if (cands.Count == 0) return null;
            // Album, das in vielen Treffern vorkommt (viele Ausgaben), ist meist das bekannte Originalalbum
            Dictionary<string, int> groupHits = new Dictionary<string, int>();
            foreach (Candidate c in cands) if (c.GroupId != null) { int n; groupHits.TryGetValue(c.GroupId, out n); groupHits[c.GroupId] = n + 1; }
            foreach (Candidate c in cands) if (c.GroupId != null) c.Score += Math.Min(4, groupHits[c.GroupId] - 1);
            cands = cands.OrderByDescending(c => c.Score).ThenBy(c => string.IsNullOrEmpty(c.Year) ? "9999" : c.Year).ToList();

            OnlineInfo info = new OnlineInfo { Album = cands[0].Album, Year = cands[0].Year };
            // Album sofort anzeigen – das Cover (archive.org, teils langsam) kommt hinterher
            if (working != null) Publish(working, new OnlineInfo { Album = info.Album, Year = info.Year });
            // Cover: erst das Gruppen-Cover des besten Albums, dann einzelne Ausgaben (höchstens 4 Anfragen)
            List<string> tries = new List<string>();
            if (cands[0].GroupId != null) tries.Add("https://coverartarchive.org/release-group/" + cands[0].GroupId + "/front-250");
            foreach (Candidate c in cands.Take(3)) tries.Add("https://coverartarchive.org/release/" + c.ReleaseId + "/front-250");
            foreach (string u in tries.Distinct().Take(4))
            {
                bool err;
                byte[] img = Get(u, false, out err);
                if (img == null) continue;
                try
                {
                    using (MemoryStream ms = new MemoryStream(img)) using (Image test = Image.FromStream(ms)) { }
                    Directory.CreateDirectory(Path.GetDirectoryName(imgFile));
                    File.WriteAllBytes(imgFile, img);
                    info.CoverFile = imgFile;
                    break;
                }
                catch { }
            }
            return info;
        }

        // HTTP GET; 404 = kein Treffer (kein Fehler). Bei MusicBrainz wird der Abstand von 1 Anfrage/Sek. eingehalten.
        // MusicBrainz lehnt bei Last zeitweise mit 503 ab → bis zu 3 Versuche mit wachsender Pause
        static byte[] Get(string url, bool musicBrainz, out bool networkError)
        {
            byte[] r = null;
            networkError = false;
            for (int attempt = 0; attempt < (musicBrainz ? 3 : 1); attempt++)
            {
                r = GetOnce(url, musicBrainz, out networkError);
                if (r != null || !networkError) break;
                if (musicBrainz)
                {
                    DateTime pause = DateTime.UtcNow.AddSeconds(2 + attempt * 3);
                    if (pause > nextMb) nextMb = pause;
                }
            }
            return r;
        }

        static byte[] GetOnce(string url, bool musicBrainz, out bool networkError)
        {
            networkError = false;
            if (musicBrainz)
            {
                TimeSpan wait = nextMb - DateTime.UtcNow;
                if (wait > TimeSpan.Zero) Thread.Sleep(wait);
                nextMb = DateTime.UtcNow.AddMilliseconds(1100);
            }
            try
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                req.UserAgent = UserAgent;
                req.Accept = musicBrainz ? "application/json" : "image/*";
                req.Timeout = 15000; req.ReadWriteTimeout = 15000;
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (Stream s = resp.GetResponseStream())
                using (MemoryStream ms = new MemoryStream())
                {
                    s.CopyTo(ms);
                    return ms.ToArray();
                }
            }
            catch (WebException ex)
            {
                HttpWebResponse r = ex.Response as HttpWebResponse;
                // 404 = nichts gefunden; alles andere (kein Netz, 429, 5xx) = später erneut versuchen
                if (r == null || (int)r.StatusCode >= 500 || (int)r.StatusCode == 429) networkError = true;
                if (musicBrainz && networkError)
                {
                    lastError = r == null ? ex.Status.ToString() : "HTTP " + (int)r.StatusCode;
                    // MusicBrainz nennt bei Überlast oft die Wartezeit (Retry-After, Sekunden)
                    int ra;
                    if (r != null && int.TryParse(r.Headers["Retry-After"], out ra) && ra > 0)
                        nextMb = DateTime.UtcNow.AddSeconds(Math.Min(ra, 30));
                }
                return null;
            }
            catch { networkError = true; return null; }
        }

        static OnlineInfo LoadCache(string meta, string img)
        {
            try
            {
                if (!File.Exists(meta)) return null;
                string[] l = File.ReadAllLines(meta, Encoding.UTF8);
                if (l.Length < 4 || l[0] != "v2") return null;   // v1 = vor der Bereinigung der Suchbegriffe
                if (l[1] == "none")
                {
                    long ticks;
                    if (long.TryParse(l[2], out ticks) && (DateTime.UtcNow - new DateTime(ticks, DateTimeKind.Utc)).TotalDays > MissRetryDays) return null;
                    return new OnlineInfo();
                }
                return new OnlineInfo
                {
                    Album = l[2].Length == 0 ? null : l[2],
                    Year = l[3].Length == 0 ? null : l[3],
                    CoverFile = File.Exists(img) ? img : null
                };
            }
            catch { return null; }
        }

        static void SaveCache(string meta, OnlineInfo info)
        {
            try
            {
                Directory.CreateDirectory(cacheDir);
                string[] l = info == null
                    ? new[] { "v2", "none", DateTime.UtcNow.Ticks.ToString(), "" }
                    : new[] { "v2", "ok", info.Album ?? "", info.Year ?? "" };
                File.WriteAllLines(meta, l, Encoding.UTF8);
            }
            catch { }
        }

        static readonly System.Text.RegularExpressions.Regex VariantWords = new System.Text.RegularExpressions.Regex(
            @"(remix|mix|rmx|version|edit|live|teaser|instrumental|karaoke|acoustic|demo|cover|bootleg|mashup)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        static string Norm(string s)
        {
            StringBuilder b = new StringBuilder();
            foreach (char c in s.ToLowerInvariant()) if (char.IsLetterOrDigit(c)) b.Append(c);
            return b.ToString();
        }

        static string Esc(string s) { return s.Replace("\\", "\\\\").Replace("\"", "\\\""); }

        // Einzelbegriffe für die lockere Suche: Lucene-Sonderzeichen durch Leerzeichen ersetzen
        static string Terms(string s)
        {
            string r = Regex.Replace(s, @"[+\-&|!(){}\[\]^""~*?:\\/]", " ");
            return Regex.Replace(r, @"\s+", " ").Trim();
        }

        static string Hash(string s)
        {
            using (System.Security.Cryptography.SHA1 h = System.Security.Cryptography.SHA1.Create())
                return BitConverter.ToString(h.ComputeHash(Encoding.UTF8.GetBytes(s))).Replace("-", "").ToLowerInvariant();
        }

        static object Field(object o, string k)
        {
            Dictionary<string, object> d = o as Dictionary<string, object>;
            object v;
            return d != null && d.TryGetValue(k, out v) ? v : null;
        }

        static object[] Arr(object o) { return o as object[] ?? new object[0]; }

        static int ToInt(object o)
        {
            if (o is int) return (int)o;
            int r; return o != null && int.TryParse(Convert.ToString(o), out r) ? r : 0;
        }
    }

    // ------------------------------------------------------------------ Mitte oben: Cover, Countdown, Playlist-Status
    class NowState
    {
        public Track Current, Next;
        public bool Playing, Paused, Fading, HasNext;
        public double Countdown;        // Sekunden bis zur Überblendung (bzw. bis Playlist-Ende)
        public double Progress;         // 0..1: Weg bis zur Überblendung bzw. Fortschritt der Überblendung
        public int Index, Count;        // Index 0-basiert, -1 = unbekannt
        public double PlaylistLeft;     // Restzeit der Playlist in Sekunden
        public bool Repeat;
    }

    class NowPanel : Control
    {
        static readonly Color Pink = Color.FromArgb(255, 80, 140), Dim = Color.FromArgb(150, 150, 165),
            Fg = Color.FromArgb(235, 235, 240), BarBg = Color.FromArgb(50, 50, 64);
        NowState st = new NowState();
        Track coverCurFor, coverNextFor;
        Image coverCur, coverNext;
        string lastKey;
        Font fCap = new Font("Segoe UI", 8f, FontStyle.Bold), fBig = new Font("Segoe UI", 28f, FontStyle.Bold), fSmall = new Font("Segoe UI", 8.5f);

        public NowPanel()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.ResizeRedraw | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        public void SetState(NowState s)
        {
            st = s;
            if (s.Current != coverCurFor) { Swap(ref coverCur, s.Current == null ? null : s.Current.LoadCover()); coverCurFor = s.Current; }
            if (s.Next != coverNextFor) { Swap(ref coverNext, s.Next == null ? null : s.Next.LoadCover()); coverNextFor = s.Next; }
            // nur neu zeichnen, wenn sich die Anzeige ändert
            string key = (s.Current == null ? "" : s.Current.Path) + "|" + (s.Next == null ? "" : s.Next.Path) + "|" + s.Playing + s.Paused + s.Fading +
                "|" + Fmt(s.Countdown) + "|" + (int)(s.Progress * 200) + "|" + s.Index + "/" + s.Count + "|" + Fmt(s.PlaylistLeft) + s.Repeat;
            if (key != lastKey) { lastKey = key; Invalidate(); }
        }

        // Online-Cover ist nachträglich eingetroffen → beim nächsten SetState neu laden
        public void RefreshCover(Track t)
        {
            if (t == coverCurFor) coverCurFor = null;
            if (t == coverNextFor) coverNextFor = null;
            lastKey = null;
        }

        static void Swap(ref Image field, Image img)
        {
            if (field != null) field.Dispose();
            field = img;
        }

        static string Fmt(double s)
        {
            if (double.IsNaN(s) || s < 0) s = 0;
            int t = (int)Math.Ceiling(s);
            return t >= 3600 ? string.Format("{0}:{1:00}:{2:00}", t / 3600, (t / 60) % 60, t % 60) : string.Format("{0}:{1:00}", t / 60, t % 60);
        }

        static GraphicsPath Rounded(RectangleF r, float rad)
        {
            GraphicsPath p = new GraphicsPath();
            float d = rad * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        void DrawCover(Graphics g, RectangleF r, Image img, Color border, float noteSize)
        {
            using (GraphicsPath path = Rounded(r, 8))
            {
                if (img != null)
                {
                    Region old = g.Clip;
                    g.SetClip(path, CombineMode.Intersect);
                    // quadratisch zuschneiden (center crop)
                    float s = Math.Min(img.Width, img.Height);
                    RectangleF src = new RectangleF((img.Width - s) / 2f, (img.Height - s) / 2f, s, s);
                    g.DrawImage(img, r, src, GraphicsUnit.Pixel);
                    g.Clip = old;
                }
                else
                {
                    using (LinearGradientBrush br = new LinearGradientBrush(r, Color.FromArgb(48, 40, 70), Color.FromArgb(30, 30, 44), 45f))
                        g.FillPath(br, path);
                    using (Font f = new Font("Segoe UI Symbol", noteSize))
                    using (SolidBrush b = new SolidBrush(Color.FromArgb(110, border)))
                    {
                        StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                        g.DrawString("♫", f, b, r, sf);
                    }
                }
                using (Pen p = new Pen(border, 2f)) g.DrawPath(p, path);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            float size = Math.Min(Height - 26, 150);
            RectangleF big = new RectangleF(1, 4, size, size);
            DrawCover(g, big, st.Current != null ? coverCur : null, Pink, size / 4f);
            if (st.Next != null)
            {
                float ns = Math.Max(36, size * 0.36f);
                RectangleF small = new RectangleF(big.Right - ns * 0.75f, big.Bottom - ns * 0.75f, ns, ns);
                using (SolidBrush bg = new SolidBrush(BackColor))
                using (GraphicsPath gp = Rounded(RectangleF.Inflate(small, 3, 3), 9)) g.FillPath(bg, gp);
                DrawCover(g, small, coverNext, MainForm.NextBlue, ns / 4f);
            }

            // Textspalte rechts neben dem Cover
            float x = big.Right + 26, w = Width - x - 2;
            if (w < 60) return;
            float y = 6;
            string cap; Color capColor, bigColor;
            if (!st.Playing && !st.Paused) { cap = "BEREIT"; capColor = Dim; bigColor = Dim; }
            else if (st.Fading) { cap = "ÜBERBLENDUNG"; capColor = Pink; bigColor = Fg; }
            else if (!st.HasNext) { cap = "PLAYLIST ENDET IN"; capColor = Dim; bigColor = Fg; }
            else { cap = st.Paused ? "PAUSIERT · NÄCHSTER IN" : "NÄCHSTER TITEL IN"; capColor = MainForm.NextBlue; bigColor = st.Countdown <= 10 ? Pink : MainForm.NextBlue; }
            TextRenderer.DrawText(g, cap, fCap, new Rectangle((int)x - 2, (int)y, (int)w + 2, 18), capColor, TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            y += 16;
            string bigText = (st.Playing || st.Paused) ? Fmt(st.Countdown) : "–:––";
            TextRenderer.DrawText(g, bigText, fBig, new Point((int)x - 6, (int)y), bigColor, TextFormatFlags.NoPrefix);
            y += 54;

            // Fortschrittsbalken: bis zur Überblendung (blau) bzw. Verlauf der Überblendung (pink → blau)
            RectangleF bar = new RectangleF(x, y, Math.Min(w, 170), 5);
            using (GraphicsPath bp = Rounded(bar, 2.5f)) using (SolidBrush tb = new SolidBrush(BarBg)) g.FillPath(tb, bp);
            float pr = (float)Math.Max(0, Math.Min(1, st.Progress));
            if ((st.Playing || st.Paused) && pr > 0.01f)
            {
                RectangleF fill = new RectangleF(bar.X, bar.Y, Math.Max(5, bar.Width * pr), bar.Height);
                using (GraphicsPath fp = Rounded(fill, 2.5f))
                using (Brush fb = st.Fading ? (Brush)new LinearGradientBrush(bar, Pink, MainForm.NextBlue, 0f) : new SolidBrush(MainForm.NextBlue))
                    g.FillPath(fb, fp);
            }
            y += 16;

            // Playlist-Status
            string l1 = st.Index >= 0 && st.Count > 0 ? "Titel " + (st.Index + 1) + " von " + st.Count : (st.Count > 0 ? st.Count + " Titel" : "Keine Titel");
            string l2 = st.Count > 0 ? "Playlist noch " + Fmt(st.PlaylistLeft) : "";
            TextRenderer.DrawText(g, l1, fSmall, new Rectangle((int)x - 2, (int)y, (int)w + 2, 18), Fg, TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            y += 18;
            TextRenderer.DrawText(g, l2, fSmall, new Rectangle((int)x - 2, (int)y, (int)w + 2, 18), Dim, TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }
    }

    // ------------------------------------------------------------------ Detail-Box (aktueller + nächster Titel)
    class InfoBox : Control
    {
        Track current, next;
        double currentDuration;
        static readonly Color Box = Color.FromArgb(32, 32, 44), Border = Color.FromArgb(58, 58, 74),
            Key = Color.FromArgb(140, 140, 158), Val = Color.FromArgb(235, 235, 240), Cap = Color.FromArgb(255, 80, 140);
        Font fKey = new Font("Segoe UI", 8.5f), fVal = new Font("Segoe UI", 8.5f, FontStyle.Bold), fCap = new Font("Segoe UI", 8f, FontStyle.Bold);

        public InfoBox()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.ResizeRedraw | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
        }

        public void Refresh(Track t) { if (t == current || t == next) Invalidate(); }

        public void SetTracks(Track cur, Track nxt, double curDuration)
        {
            bool changed = cur != current || nxt != next || Math.Abs(curDuration - currentDuration) > 0.5;
            current = cur; next = nxt; currentDuration = curDuration;
            if (changed) Invalidate();
        }

        static string FmtSize(long b) { return b <= 0 ? "–" : (b / 1048576.0).ToString("0.0") + " MB"; }

        static string Len(double s)
        {
            if (s <= 0) return "–";
            int t = (int)Math.Round(s);
            return string.Format("{0}:{1:00}", t / 60, t % 60);
        }

        static string Join(params string[] parts)
        {
            List<string> l = new List<string>();
            foreach (string p in parts) if (!string.IsNullOrEmpty(p)) l.Add(p);
            return l.Count == 0 ? "–" : string.Join(" · ", l.ToArray());
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (GraphicsPath p = Rounded(r, 8))
            using (SolidBrush b = new SolidBrush(Box))
            using (Pen pen = new Pen(Border))
            {
                g.FillPath(b, p);
                g.DrawPath(pen, p);
            }
            g.SmoothingMode = SmoothingMode.None;

            int x = 12, y = 8, keyW = 92, valW = Width - x - keyW - 12, line = 17;
            if (current == null)
            {
                TextRenderer.DrawText(g, "Titel-Details erscheinen hier,\nsobald ein Titel ausgewählt ist.", fKey, new Rectangle(x, y, Width - 24, Height - 16), Key, TextFormatFlags.WordBreak);
                return;
            }

            TrackDetails d = current.Details;
            TextRenderer.DrawText(g, "TITEL-DETAILS", fCap, new Point(x - 3, y), Cap);
            y += line + 1;
            OnlineInfo o = current.Online;
            bool albumOnline = string.IsNullOrEmpty(d.Album) && o != null && !string.IsNullOrEmpty(o.Album);
            Row(g, x, ref y, keyW, valW, line, albumOnline ? "Album (online)" : "Album", albumOnline ? o.Album : d.Album);
            Row(g, x, ref y, keyW, valW, line, "Jahr / Genre", Join(string.IsNullOrEmpty(d.Year) && o != null ? o.Year : d.Year, d.Genre));
            Row(g, x, ref y, keyW, valW, line, "Track", d.TrackNo);
            Row(g, x, ref y, keyW, valW, line, "Format", d.FormatLine);
            Row(g, x, ref y, keyW, valW, line, "Länge / Größe", Join(Len(currentDuration > 0 ? currentDuration : d.Duration), FmtSize(d.FileSize)));

            if (next != null && y + line * 3 + 6 <= Height)
            {
                y += 5;
                using (Pen pen = new Pen(Border)) g.DrawLine(pen, x, y - 3, Width - 12, y - 3);
                TrackDetails n = next.Details;
                TextRenderer.DrawText(g, "NÄCHSTER TITEL", fCap, new Point(x - 3, y), MainForm.NextBlue);
                y += line + 1;
                OnlineInfo no = next.Online;
                bool nOnline = string.IsNullOrEmpty(n.Album) && no != null && !string.IsNullOrEmpty(no.Album);
                Row(g, x, ref y, keyW, valW, line, nOnline ? "Album (online)" : "Album",
                    nOnline ? Join(no.Album, string.IsNullOrEmpty(n.Year) ? no.Year : n.Year) : Join(n.Album, n.Year), MainForm.NextBlue);
                if (y + line <= Height - 4)
                    Row(g, x, ref y, keyW, valW, line, "Format", Join(Len(n.Duration), n.Bitrate > 0 ? n.Bitrate + " kbit/s" : null,
                        n.SampleRate > 0 ? (n.SampleRate / 1000.0).ToString("0.#") + " kHz" : null), MainForm.NextBlue);
            }
        }

        void Row(Graphics g, int x, ref int y, int keyW, int valW, int line, string key, string val)
        {
            Row(g, x, ref y, keyW, valW, line, key, val, Val);
        }

        void Row(Graphics g, int x, ref int y, int keyW, int valW, int line, string key, string val, Color valColor)
        {
            TextRenderer.DrawText(g, key, fKey, new Rectangle(x, y, keyW, line), Key, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, string.IsNullOrEmpty(val) ? "–" : val, fVal, new Rectangle(x + keyW, y, valW, line), valColor,
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            y += line;
        }

        static GraphicsPath Rounded(Rectangle r, int rad)
        {
            GraphicsPath p = new GraphicsPath();
            int d = rad * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }

    // ------------------------------------------------------------------ Info-Fenster
    class AboutForm : Form
    {
        public const string Website = "https://fpr-info.de/partyplayer-w11/";
        public const string LicenseUrl = "https://www.gnu.org/licenses/agpl-3.0.html";

        public static void Open(string url) { try { Process.Start(url); } catch { } }

        public AboutForm()
        {
            Color bg = Color.FromArgb(24, 24, 32), fg = Color.FromArgb(235, 235, 240), dim = Color.FromArgb(150, 150, 165), accent = Color.FromArgb(255, 80, 140);
            Text = "Info – PartyPlayer W11";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = bg; ForeColor = fg;
            Font = new Font("Segoe UI", 9.5f);
            ClientSize = new Size(440, 380);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            Version v = typeof(AboutForm).Assembly.GetName().Version;
            int y = 20;
            Func<string, float, FontStyle, Color, int, Label> add = (text, size, st, c, h) =>
            {
                Label l = new Label { Text = text, Font = new Font("Segoe UI", size, st), ForeColor = c, Location = new Point(24, y), Size = new Size(392, h), UseMnemonic = false };
                Controls.Add(l); y += h; return l;
            };
            add("PartyPlayer W11", 18f, FontStyle.Bold, fg, 38);
            add("Version " + v.Major + "." + v.Minor + "." + v.Build, 10f, FontStyle.Regular, accent, 28);
            add("Portabler MP3-Player mit Überblendung – spielt alle MP3s eines Ordners ohne Pausen zwischen den Liedern.", 9.5f, FontStyle.Regular, dim, 44);

            y += 4;
            add("Website", 8.5f, FontStyle.Bold, accent, 20);
            LinkLabel site = new LinkLabel { Text = "fpr-info.de/partyplayer-w11", Location = new Point(24, y), AutoSize = true, LinkColor = fg, ActiveLinkColor = accent, VisitedLinkColor = fg };
            site.LinkClicked += delegate { Open(Website); };
            Controls.Add(site); y += 30;

            add("Lizenz", 8.5f, FontStyle.Bold, accent, 20);
            LinkLabel lic = new LinkLabel { Text = "GNU Affero General Public License v3.0 (AGPL-3.0)", Location = new Point(24, y), AutoSize = true, LinkColor = fg, ActiveLinkColor = accent, VisitedLinkColor = fg };
            lic.LinkClicked += delegate { Open(LicenseUrl); };
            Controls.Add(lic); y += 24;
            add("Freie Software ohne jede Gewährleistung. Weitergabe und Änderung sind unter den Bedingungen der AGPL-3.0 erlaubt.", 8.5f, FontStyle.Regular, dim, 36);
            y += 4;
            add("Online-Cover und Albumdaten", 8.5f, FontStyle.Bold, accent, 20);
            // breiter und zweizeilig: je nach Schriftdarstellung passt der Text nicht in 392 px und wurde abgeschnitten
            add("MusicBrainz (musicbrainz.org) und Cover Art Archive (coverartarchive.org)", 8.5f, FontStyle.Regular, dim, 36).Width = 412;

            Button ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Size = new Size(90, 30), Location = new Point(ClientSize.Width - 114, ClientSize.Height - 46), FlatStyle = FlatStyle.Flat, BackColor = accent, ForeColor = Color.White };
            ok.FlatAppearance.BorderSize = 0;
            Controls.Add(ok);
            AcceptButton = ok; CancelButton = ok;
        }
    }

    // ------------------------------------------------------------------ Einstellungen (portabel)
    class Settings
    {
        public Dictionary<string, string> V = new Dictionary<string, string>();
        string file;

        public Settings()
        {
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            file = Path.Combine(dir, "PartyPlayer.ini");
            if (!File.Exists(file) && !CanWrite(dir))
            {
                string ad = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PartyPlayer");
                try { Directory.CreateDirectory(ad); } catch { }
                file = Path.Combine(ad, "PartyPlayer.ini");
            }
            try
            {
                if (File.Exists(file))
                    foreach (string l in File.ReadAllLines(file, Encoding.UTF8))
                    {
                        int i = l.IndexOf('=');
                        if (i > 0) V[l.Substring(0, i).Trim()] = l.Substring(i + 1).Trim();
                    }
            }
            catch { }
        }

        static bool CanWrite(string dir)
        {
            try
            {
                string t = Path.Combine(dir, ".pp_write_test");
                File.WriteAllText(t, "x"); File.Delete(t);
                return true;
            }
            catch { return false; }
        }

        public string Get(string k, string d) { string v; return V.TryGetValue(k, out v) ? v : d; }
        public bool GetBool(string k, bool d) { string v = Get(k, null); return v == null ? d : v == "1"; }
        public decimal GetDec(string k, decimal d)
        {
            decimal r;
            return decimal.TryParse(Get(k, null), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out r) ? r : d;
        }
        public void Set(string k, object v)
        {
            if (v is bool) V[k] = (bool)v ? "1" : "0";
            else V[k] = Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture);
        }

        public void Save()
        {
            try { File.WriteAllLines(file, V.Select(kv => kv.Key + "=" + kv.Value).ToArray(), Encoding.UTF8); } catch { }
        }
    }

    // ------------------------------------------------------------------ Hauptfenster
    class MainForm : Form
    {
        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)] static extern int StrCmpLogicalW(string a, string b);
        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h, int id, uint mod, uint vk);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h, int id);

        static readonly Color Bg = Color.FromArgb(24, 24, 32), Bg2 = Color.FromArgb(34, 34, 44),
            Fg = Color.FromArgb(235, 235, 240), Dim = Color.FromArgb(150, 150, 165), Accent = Color.FromArgb(255, 80, 140);
        // Blau = "als Nächstes" (Kopfzeile, Detail-Box und Playlist einheitlich); Pink = "läuft gerade"
        public static readonly Color NextBlue = Color.FromArgb(120, 185, 255);

        Settings settings = new Settings();
        List<Track> library = new List<Track>();
        List<Track> queue = new List<Track>();
        int pos = -1;
        string folder;
        int scanId;
        bool scanning;
        DateTime errorUntil;
        Random rnd = new Random();

        Deck cur, other;
        bool playing, paused, fading;
        double fadeLen, fadeElapsed;
        // Pause sanft: Lautstärkefaktor 0…1, der beim Pausieren aus- und beim Fortsetzen eingeblendet wird
        const double PauseFadeSeconds = 0.8;
        double pauseGain = 1;
        int pauseDir;               // -1 = blendet aus (danach Pause), +1 = blendet ein, 0 = ruhig
        int Master { get { return (int)Math.Round(volume.Value * pauseGain); } }
        Stopwatch clock = Stopwatch.StartNew();
        double lastTick;

        Label lblNowCap, lblNow, lblArtist, lblNextCap, lblNext, lblElapsed, lblRemain, lblFolder;
        SeekBar seek;
        InfoBox info;
        NowPanel now;
        Crossfader xfader;
        Deck deckA, deckB;          // feste Zuordnung für die Mischpult-Anzeige (cur/other wechseln sich ab)
        double fadeInLen;           // Länge der Überblendung, mit der der aktuelle Titel gestartet ist
        Visualizer viz;
        AudioMeter meter = new AudioMeter();
        Button btnPrev, btnPlay, btnPause, btnStop, btnNext, btnFolder;
        TrackBar volume;
        CheckBox chkRecursive, chkShuffle, chkRepeat, chkOnline;
        ComboBox cmbOrder;
        NumericUpDown numFade, numSkipFade;
        bool fadeInManual;          // aktueller Titel wurde von Hand gestartet (Einblend-Zone folgt dann der Titelwechsel-Zeit)
        ListView list;
        ToolStripStatusLabel status;
        System.Windows.Forms.Timer timer;

        public MainForm(string startFolder)
        {
            Text = "PartyPlayer";
            Font = new Font("Segoe UI", 9.5f);
            BackColor = Bg2;
            ForeColor = Fg;
            MinimumSize = new Size(820, 640);
            KeyPreview = true;
            AllowDrop = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            cur = new Deck();
            other = new Deck();
            deckA = cur; deckA.Name = "A";
            deckB = other; deckB.Name = "B";

            BuildUi();

            int w, h;
            if (int.TryParse(settings.Get("Width", ""), out w) && int.TryParse(settings.Get("Height", ""), out h))
                Size = new Size(Math.Max(w, 720), Math.Max(h, 520));
            else Size = new Size(1040, 820);
            StartPosition = FormStartPosition.CenterScreen;

            chkRecursive.Checked = settings.GetBool("Recursive", true);
            chkShuffle.Checked = settings.GetBool("Shuffle", false);
            chkRepeat.Checked = settings.GetBool("Repeat", true);
            chkOnline.Checked = OnlineLookup.Enabled = settings.GetBool("OnlineCovers", true);
            OnlineLookup.Init(this, delegate (Track t) { now.RefreshCover(t); info.Refresh(t); UpdateNowPanel(CurrentDisplayTrack(), NextTrack()); });
            int ord; int.TryParse(settings.Get("Order", "0"), out ord);
            cmbOrder.SelectedIndex = Math.Max(0, Math.Min(cmbOrder.Items.Count - 1, ord));
            numFade.Value = Math.Max(numFade.Minimum, Math.Min(numFade.Maximum, settings.GetDec("Crossfade", 6)));
            numSkipFade.Value = Math.Max(numSkipFade.Minimum, Math.Min(numSkipFade.Maximum, settings.GetDec("SkipFade", 2)));
            volume.Value = (int)Math.Max(0, Math.Min(100, settings.GetDec("Volume", 80)));

            chkRecursive.CheckedChanged += delegate { if (folder != null) LoadFolder(folder); };
            chkShuffle.CheckedChanged += delegate { RebuildQueue(); };
            cmbOrder.SelectedIndexChanged += delegate { if (!chkShuffle.Checked) RebuildQueue(); };
            chkRepeat.CheckedChanged += delegate { UpdateUi(); };
            chkOnline.CheckedChanged += delegate { OnlineLookup.Enabled = chkOnline.Checked; };

            timer = new System.Windows.Forms.Timer();
            timer.Interval = 40;
            timer.Tick += delegate { Tick(); };
            timer.Start();

            string f = startFolder ?? settings.Get("Folder", null);
            // erst einlesen, wenn das Fenster-Handle existiert – sonst geht das BeginInvoke des Scan-Threads ins Leere
            if (!string.IsNullOrEmpty(f) && Directory.Exists(f)) Load += delegate { LoadFolder(f); };
            UpdateUi();
        }

        // ---------------- UI-Aufbau
        Label MkLabel(float size, FontStyle st, Color c, int height)
        {
            Label l = new Label();
            l.Font = new Font("Segoe UI", size, st);
            l.ForeColor = c;
            l.AutoEllipsis = true;
            l.Dock = DockStyle.Top;
            l.Height = height;
            l.UseMnemonic = false;
            return l;
        }

        Button MkButton(string text, string tip, EventHandler click)
        {
            Button b = new Button();
            b.Text = text;
            b.Font = new Font("Segoe UI Symbol", 15f);
            b.Size = new Size(58, 46);
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderColor = Color.FromArgb(70, 70, 85);
            b.BackColor = Bg;
            b.ForeColor = Fg;
            b.Margin = new Padding(0, 0, 6, 0);
            b.Click += click;
            new ToolTip().SetToolTip(b, tip);
            return b;
        }

        void BuildUi()
        {
            // Kopfbereich: aktueller + nächster Titel
            Panel header = new Panel { Dock = DockStyle.Top, Height = 196, BackColor = Bg, Padding = new Padding(18, 12, 14, 8) };
            info = new InfoBox { Dock = DockStyle.Right, Width = 370, BackColor = Bg };
            Panel infoGap = new Panel { Dock = DockStyle.Right, Width = 16, BackColor = Bg };
            now = new NowPanel { Dock = DockStyle.Right, Width = 330, BackColor = Bg };
            Panel nowGap = new Panel { Dock = DockStyle.Right, Width = 16, BackColor = Bg };
            // Mittelteil passt sich der Fensterbreite an; links bleiben mind. 280 px für die Titel
            header.Resize += delegate
            {
                int avail = header.ClientSize.Width - header.Padding.Horizontal - info.Width - infoGap.Width - nowGap.Width - 280;
                int w = Math.Min(340, avail);
                now.Visible = nowGap.Visible = w >= 240;
                if (now.Visible) now.Width = w;
            };
            lblNowCap = MkLabel(9f, FontStyle.Bold, Accent, 20); lblNowCap.Text = "JETZT LÄUFT";
            lblNow = MkLabel(22f, FontStyle.Bold, Fg, 46);
            lblArtist = MkLabel(13f, FontStyle.Regular, Dim, 30);
            lblNextCap = MkLabel(9f, FontStyle.Bold, NextBlue, 26); lblNextCap.TextAlign = ContentAlignment.BottomLeft; lblNextCap.Text = "ALS NÄCHSTES";
            lblNext = MkLabel(12f, FontStyle.Regular, NextBlue, 26);
            header.Controls.AddRange(new Control[] { lblNext, lblNextCap, lblArtist, lblNow, lblNowCap, nowGap, now, infoGap, info });

            // Wellenform + Pegelanzeige
            Panel vizPanel = new Panel { Dock = DockStyle.Top, Height = 78, BackColor = Bg, Padding = new Padding(18, 2, 14, 6) };
            viz = new Visualizer { Dock = DockStyle.Fill, BackColor = Bg };
            vizPanel.Controls.Add(viz);

            // Fortschritt
            Panel seekPanel = new Panel { Dock = DockStyle.Top, Height = 34, BackColor = Bg, Padding = new Padding(14, 0, 14, 6) };
            lblElapsed = new Label { Dock = DockStyle.Left, Width = 58, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Dim, Text = "0:00" };
            lblRemain = new Label { Dock = DockStyle.Right, Width = 62, TextAlign = ContentAlignment.MiddleRight, ForeColor = Dim, Text = "-0:00" };
            seek = new SeekBar { Dock = DockStyle.Fill, BackColor = Bg };
            seek.SeekRequested = SeekTo;
            seekPanel.Controls.AddRange(new Control[] { seek, lblRemain, lblElapsed });

            // Bedienelemente
            // Bedienleiste: links die Knöpfe, rechts der Crossfader im Mischpult-Look
            Panel ctlHost = new Panel { Dock = DockStyle.Top, Height = 62, BackColor = Bg2 };
            FlowLayoutPanel ctl = new FlowLayoutPanel { Dock = DockStyle.Fill, BackColor = Bg2, Padding = new Padding(16, 8, 16, 6), WrapContents = false };
            xfader = new Crossfader { Dock = DockStyle.Right, Width = 400, BackColor = Bg2 };
            Panel xfPad = new Panel { Dock = DockStyle.Right, Width = 14, BackColor = Bg2 };
            Panel xfHolder = new Panel { Dock = DockStyle.Right, Width = 400, BackColor = Bg2, Padding = new Padding(0, 6, 0, 6) };
            xfader.Dock = DockStyle.Fill;
            xfHolder.Controls.Add(xfader);
            ctlHost.Controls.Add(ctl);
            ctlHost.Controls.Add(xfHolder);
            ctlHost.Controls.Add(xfPad);
            // Crossfader nur zeigen, wenn genug Platz neben den Knöpfen ist (Knöpfe + Lautstärke + Info ≈ 660 px)
            ctlHost.Layout += delegate
            {
                int w = Math.Min(460, ctlHost.ClientSize.Width - 620 - xfPad.Width);
                bool show = w >= 300;
                if (xfHolder.Visible != show) xfHolder.Visible = show;
                if (show && xfHolder.Width != w) xfHolder.Width = w;
            };
            btnPrev = MkButton("⏮", "Vorheriger Titel (Medientaste)", delegate { Prev(); });
            btnPlay = MkButton("▶", "Abspielen / Fortsetzen", delegate { Play(); });
            btnPause = MkButton("⏸", "Pause – erneut drücken zum Fortsetzen (Leertaste)", delegate { Pause(); });
            btnStop = MkButton("⏹", "Stopp", delegate { StopAll(); });
            btnNext = MkButton("⏭", "Nächster Titel – mit Überblendung", delegate { Next(); });
            Label lv = new Label { Text = "🔊", Font = new Font("Segoe UI Symbol", 13f), AutoSize = true, Margin = new Padding(18, 10, 0, 0) };
            volume = new TrackBar { Minimum = 0, Maximum = 100, TickStyle = TickStyle.None, Width = 130, Margin = new Padding(0, 8, 0, 0), BackColor = Bg2 };
            volume.ValueChanged += delegate { if (!fading) cur.Volume = Master; };
            Button btnInfo = MkButton("ⓘ", "Info: Version, Website und Lizenz", delegate { using (AboutForm a = new AboutForm()) a.ShowDialog(this); });
            btnInfo.Margin = new Padding(24, 0, 0, 0);
            ctl.Controls.AddRange(new Control[] { btnPrev, btnPlay, btnPause, btnStop, btnNext, lv, volume, btnInfo });

            // Optionen
            FlowLayoutPanel opt = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, BackColor = Bg2, Padding = new Padding(14, 2, 14, 8) };
            btnFolder = new Button { Text = "Ordner wählen…", AutoSize = true, FlatStyle = FlatStyle.Flat, BackColor = Bg, ForeColor = Fg, Margin = new Padding(3, 3, 12, 3) };
            btnFolder.FlatAppearance.BorderColor = Color.FromArgb(70, 70, 85);
            btnFolder.Click += delegate { ChooseFolder(); };
            chkRecursive = new CheckBox { Text = "Unterordner einbeziehen", AutoSize = true, Margin = new Padding(3, 7, 12, 3) };
            Label lo = new Label { Text = "Reihenfolge:", AutoSize = true, Margin = new Padding(3, 8, 0, 3) };
            cmbOrder = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200, Margin = new Padding(3, 4, 12, 3) };
            cmbOrder.Items.AddRange(new object[] { "Dateiname", "Ordner + Dateiname", "Titel", "Interpret, dann Titel", "Datum (älteste zuerst)", "Datum (neueste zuerst)" });
            chkShuffle = new CheckBox { Text = "Zufall (Shuffle)", AutoSize = true, Margin = new Padding(3, 7, 12, 3) };
            chkRepeat = new CheckBox { Text = "Endlos wiederholen", AutoSize = true, Margin = new Padding(3, 7, 12, 3) };
            chkOnline = new CheckBox { Text = "Cover online suchen", AutoSize = true, Margin = new Padding(3, 7, 12, 3) };
            new ToolTip { AutoPopDelay = 15000 }.SetToolTip(chkOnline, "Fehlen Cover oder Album im MP3, werden sie für den laufenden und den nächsten Titel\n" +
                "bei MusicBrainz / Cover Art Archive gesucht. Dabei werden Interpret und Titel übertragen.\n" +
                "Ergebnisse werden lokal zwischengespeichert, jeder Titel wird nur einmal abgefragt.");
            Label lf = new Label { Text = "Überblendung (Sek.):", AutoSize = true, Margin = new Padding(3, 8, 0, 3) };
            numFade = new NumericUpDown { Minimum = 0, Maximum = 30, DecimalPlaces = 1, Increment = 0.5m, Width = 60, Margin = new Padding(3, 5, 3, 3) };
            new ToolTip { AutoPopDelay = 15000 }.SetToolTip(numFade, "Gesamtdauer der Überlappung, aufgeteilt in zwei Hälften:\n" +
                "erst wird das neue Lied eingeblendet (das alte läuft voll weiter),\n" +
                "dann wird das alte ausgeblendet. Beispiel: 16 s = 2 × 8 s.");
            Label ls = new Label { Text = "bei Titelwechsel (Sek.):", AutoSize = true, Margin = new Padding(3, 8, 0, 3) };
            numSkipFade = new NumericUpDown { Minimum = 0, Maximum = 30, DecimalPlaces = 1, Increment = 0.5m, Width = 60, Margin = new Padding(3, 5, 12, 3) };
            new ToolTip { AutoPopDelay = 15000 }.SetToolTip(numSkipFade, "Dauer der Überblendung, wenn du selbst den Titel wechselst\n" +
                "(⏭ / ⏮, Doppelklick oder Enter in der Playlist, Medientasten).\n" +
                "Ebenfalls zwei Hälften: erst einblenden, dann ausblenden. 0 = harter Wechsel.");
            opt.Controls.AddRange(new Control[] { btnFolder, chkRecursive, lo, cmbOrder, chkShuffle, chkRepeat, lf, numFade, ls, numSkipFade, chkOnline });

            // Playlist
            list = new ListView
            {
                Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, VirtualMode = true,
                HideSelection = false, MultiSelect = false, BackColor = Color.FromArgb(28, 28, 36), ForeColor = Fg,
                BorderStyle = BorderStyle.None, HeaderStyle = ColumnHeaderStyle.Nonclickable
            };
            list.Columns.Add("#", 50, HorizontalAlignment.Right);
            list.Columns.Add("Titel", 300);
            list.Columns.Add("Interpret", 200);
            list.Columns.Add("Datei", 340);
            list.RetrieveVirtualItem += List_RetrieveVirtualItem;
            list.DoubleClick += delegate { if (list.SelectedIndices.Count > 0) PlayIndex(list.SelectedIndices[0], true); };
            list.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter && list.SelectedIndices.Count > 0) { PlayIndex(list.SelectedIndices[0], true); e.Handled = true; } };

            StatusStrip ss = new StatusStrip { BackColor = Bg, ForeColor = Dim, SizingGrip = true };
            status = new ToolStripStatusLabel { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
            ss.Items.Add(status);
            ToolStripStatusLabel web = new ToolStripStatusLabel("fpr-info.de") { IsLink = true, LinkColor = Accent, ActiveLinkColor = Fg, LinkBehavior = LinkBehavior.HoverUnderline, ToolTipText = "Projektseite öffnen" };
            web.Click += delegate { AboutForm.Open(AboutForm.Website); };
            ss.Items.Add(web);
            lblFolder = new Label(); // Platzhalter (Pfad steht in der Statuszeile)

            Controls.Add(list);
            Controls.Add(ss);
            Controls.Add(opt);
            Controls.Add(ctlHost);
            Controls.Add(seekPanel);
            Controls.Add(vizPanel);
            Controls.Add(header);

            DragEnter += (s, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; };
            DragDrop += (s, e) =>
            {
                string[] files = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (files == null || files.Length == 0) return;
                string p = Directory.Exists(files[0]) ? files[0] : Path.GetDirectoryName(files[0]);
                LoadFolder(p);
            };
        }

        void List_RetrieveVirtualItem(object sender, RetrieveVirtualItemEventArgs e)
        {
            Track t = e.ItemIndex < queue.Count ? queue[e.ItemIndex] : null;
            ListViewItem it = new ListViewItem((e.ItemIndex + 1).ToString());
            if (t != null)
            {
                it.SubItems.Add(t.Title);
                it.SubItems.Add(t.Artist);
                string rel = t.Path;
                if (folder != null && rel.StartsWith(folder, StringComparison.OrdinalIgnoreCase)) rel = rel.Substring(folder.Length).TrimStart('\\');
                it.SubItems.Add(rel);
                if (e.ItemIndex == pos && (playing || paused))
                {
                    it.ForeColor = Accent;
                    it.Font = new Font(list.Font, FontStyle.Bold);
                }
                else if (e.ItemIndex == NextIndex(pos)) it.ForeColor = NextBlue;
            }
            e.Item = it;
        }

        // ---------------- Ordner laden
        void ChooseFolder()
        {
            using (FolderBrowserDialog d = new FolderBrowserDialog())
            {
                d.Description = "Ordner mit MP3-Dateien wählen";
                if (folder != null && Directory.Exists(folder)) d.SelectedPath = folder;
                if (d.ShowDialog(this) == DialogResult.OK) LoadFolder(d.SelectedPath);
            }
        }

        void LoadFolder(string path)
        {
            folder = path.TrimEnd('\\');
            if (folder.EndsWith(":")) folder += "\\";
            int id = ++scanId;
            bool rec = chkRecursive.Checked;
            scanning = true;
            status.Text = "Lese Ordner … " + folder;
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<string> files = new List<string>();
                CollectFiles(folder, rec, files, id);
                List<Track> tracks = new List<Track>(files.Count);
                for (int i = 0; i < files.Count; i++)
                {
                    if (id != scanId) return;
                    tracks.Add(Track.FromFile(files[i]));
                    if (i % 50 == 0)
                    {
                        int n = i;
                        try { BeginInvoke((Action)delegate { if (id == scanId) status.Text = "Lese Tags … " + n + " / " + files.Count; }); } catch { }
                    }
                }
                try
                {
                    BeginInvoke((Action)delegate
                    {
                        if (id != scanId) return;
                        scanning = false;
                        library = tracks;
                        RebuildQueue();
                    });
                }
                catch { }
            });
        }

        void CollectFiles(string dir, bool rec, List<string> files, int id)
        {
            if (id != scanId) return;
            try
            {
                foreach (string f in Directory.EnumerateFiles(dir, "*.mp3"))
                    if (string.Equals(Path.GetExtension(f), ".mp3", StringComparison.OrdinalIgnoreCase)) files.Add(f);
            }
            catch { }
            if (!rec) return;
            try
            {
                foreach (string d in Directory.EnumerateDirectories(dir))
                {
                    try { if ((new DirectoryInfo(d).Attributes & FileAttributes.ReparsePoint) != 0) continue; } catch { continue; }
                    CollectFiles(d, true, files, id);
                }
            }
            catch { }
        }

        void RebuildQueue()
        {
            Track current = (playing || paused) ? cur.Track : (pos >= 0 && pos < queue.Count ? queue[pos] : null);
            List<Track> l = new List<Track>(library);
            if (chkShuffle.Checked)
            {
                Shuffle(l, 0, l.Count);
                if (current != null)
                {
                    int i = l.IndexOf(current);
                    if (i > 0) { l.RemoveAt(i); l.Insert(0, current); }
                }
            }
            else
            {
                Comparison<Track> cmp;
                switch (cmbOrder.SelectedIndex)
                {
                    case 1: cmp = (a, b) => StrCmpLogicalW(a.Path, b.Path); break;
                    case 2: cmp = (a, b) => StrCmpLogicalW(a.Title, b.Title); break;
                    case 3: cmp = (a, b) => { int c = StrCmpLogicalW(a.Artist, b.Artist); return c != 0 ? c : StrCmpLogicalW(a.Title, b.Title); }; break;
                    case 4: cmp = (a, b) => a.Modified.CompareTo(b.Modified); break;
                    case 5: cmp = (a, b) => b.Modified.CompareTo(a.Modified); break;
                    default: cmp = (a, b) => { int c = StrCmpLogicalW(a.FileName, b.FileName); return c != 0 ? c : StrCmpLogicalW(a.Path, b.Path); }; break;
                }
                l.Sort(cmp);
            }
            queue = l;
            pos = current != null ? queue.IndexOf(current) : (queue.Count > 0 ? 0 : -1);
            if (!(playing || paused) && pos < 0 && queue.Count > 0) pos = 0;
            list.VirtualListSize = queue.Count;
            list.Invalidate();
            UpdateUi();
        }

        void Shuffle(List<Track> l, int start, int count)
        {
            for (int i = start + count - 1; i > start; i--)
            {
                int j = start + rnd.Next(i - start + 1);
                Track t = l[i]; l[i] = l[j]; l[j] = t;
            }
        }

        int NextIndex(int from)
        {
            if (queue.Count == 0) return -1;
            if (from + 1 < queue.Count) return from + 1;
            return chkRepeat.Checked ? 0 : -1;
        }

        Track NextTrack()
        {
            int i = NextIndex(pos);
            return i >= 0 ? queue[i] : null;
        }

        // Wird aufgerufen, sobald ein neuer Titel "aktuell" wird
        void OnCurrentChanged()
        {
            // Shuffle + Endlos: beim letzten Titel die übrigen neu mischen,
            // damit die nächste Runde eine neue Reihenfolge hat.
            if (chkShuffle.Checked && chkRepeat.Checked && pos == queue.Count - 1 && queue.Count > 2)
            {
                Shuffle(queue, 0, queue.Count - 1);
            }
            list.Invalidate();
            if (pos >= 0 && pos < queue.Count) { try { list.EnsureVisible(pos); } catch { } }
            UpdateUi();
        }

        // ---------------- Wiedergabe-Steuerung
        double CrossfadeSeconds { get { return (double)numFade.Value; } }
        // Überblendung bei manuellem Titelwechsel (⏭ / ⏮ / Doppelklick), unabhängig von der automatischen
        double SkipFadeSeconds { get { return (double)numSkipFade.Value; } }

        void StartSkip(int index)
        {
            StartTransition(index, SkipFadeSeconds);
            fadeInManual = fadeInLen > 0;
        }

        void PlayIndex(int index, bool allowFade)
        {
            if (index < 0 || index >= queue.Count) return;
            if (allowFade && playing && !paused)
            {
                StartSkip(index);
                return;
            }
            HardPlay(index);
        }

        void HardPlay(int index)
        {
            cur.Stop(); other.Stop();
            fading = false;
            fadeInLen = 0;
            pos = index;
            cur.Load(queue[index]);
            pauseGain = 1; pauseDir = 0;
            cur.Volume = volume.Value;
            cur.Play();
            playing = true; paused = false;
            OnCurrentChanged();
        }

        void StartTransition(int index, double len)
        {
            if (index < 0 || index >= queue.Count) return;
            if (fading) FinishFade();
            Track t = queue[index];
            Deck inc = other;
            if (inc.Track != t || inc.Started) inc.Load(t);
            bool doFade = len > 0.05;
            inc.Volume = doFade ? 0 : Master;
            inc.Play();
            Deck old = cur;
            cur = inc;
            other = old;
            pos = index;
            fadeLen = len;
            fadeElapsed = 0;
            fadeInLen = len > 0.05 ? len : 0;
            fadeInManual = false;
            fading = doFade;
            if (!doFade) old.Stop();
            playing = true; paused = false;
            OnCurrentChanged();
        }

        void FinishFade()
        {
            if (!fading) return;
            other.Stop();
            fading = false;
            cur.Volume = Master;
        }

        // Leertaste / Medientaste: umschalten
        void PlayPause()
        {
            if (playing && !paused && pauseDir >= 0) Pause(); else Play();
        }

        // ▶: startet die Wiedergabe bzw. setzt eine Pause fort
        void Play()
        {
            if (!playing)
            {
                if (queue.Count == 0) { ChooseFolder(); return; }
                HardPlay(pos >= 0 && pos < queue.Count ? pos : 0);
            }
            else if (paused)
            {
                // leise starten und im Takt einblenden
                pauseGain = 0; pauseDir = 1;
                ApplyVolumes();
                cur.Play();
                if (fading) other.Play();
                paused = false;
            }
            else if (pauseDir < 0) pauseDir = 1;   // Ausblenden abbrechen, wieder einblenden
            UpdateUi();
        }

        // ⏸: blendet aus und pausiert dann; erneutes Drücken setzt fort (mit Einblenden)
        void Pause()
        {
            if (!playing) return;
            if (paused || pauseDir < 0) { Play(); return; }
            pauseDir = -1;
            UpdateUi();
        }

        // tatsächliches Anhalten, sobald ausgeblendet ist
        void PauseNow()
        {
            cur.Pause();
            if (fading) other.Pause();
            paused = true;
            pauseDir = 0;
        }

        // Lautstärken beider Decks aus Master, Pause-Faktor und Überblendung setzen
        void ApplyVolumes()
        {
            int master = Master;
            if (fading)
            {
                double t = fadeLen > 0 ? Math.Min(1, fadeElapsed / fadeLen) : 1;
                // Zwei Hälften nacheinander (z. B. 16 s = 2 × 8 s):
                // 1. Hälfte: neues Lied wird lauter, altes bleibt voll; 2. Hälfte: altes wird leiser, neues bleibt voll
                double fadeIn = Math.Min(1, t * 2), fadeOut = Math.Max(0, t * 2 - 1);
                cur.Volume = (int)Math.Round(master * Math.Sin(fadeIn * Math.PI / 2));
                other.Volume = (int)Math.Round(master * Math.Cos(fadeOut * Math.PI / 2));
            }
            else cur.Volume = master;
        }

        void StopAll()
        {
            cur.Stop(); other.Stop();
            fading = false; playing = false; paused = false;
            pauseGain = 1; pauseDir = 0;
            list.Invalidate();
            UpdateUi();
        }

        void Next()
        {
            int ni = NextIndex(pos);
            if (ni < 0) ni = queue.Count > 0 ? 0 : -1;
            if (ni < 0) return;
            if (pauseDir < 0) pauseDir = 1;   // Titelwechsel während des Ausblendens: wieder einblenden statt pausieren
            if (playing && !paused) StartSkip(ni);
            else if (paused) HardPlay(ni);
            else { pos = ni; list.Invalidate(); UpdateUi(); }
        }

        void Prev()
        {
            if (playing && cur.Position > 4)
            {
                FinishFade();
                cur.Position = 0;
                return;
            }
            if (queue.Count == 0) return;
            int pi = pos - 1;
            if (pi < 0) pi = chkRepeat.Checked ? queue.Count - 1 : 0;
            if (pauseDir < 0) pauseDir = 1;
            if (playing && !paused) StartSkip(pi);
            else if (paused) HardPlay(pi);
            else { pos = pi; list.Invalidate(); UpdateUi(); }
        }

        void SeekTo(double sec)
        {
            if (!playing) return;
            FinishFade();
            cur.Position = sec;
        }

        // ---------------- Takt: Überblendung, Titelwechsel, Anzeige
        void Tick()
        {
            double now = clock.Elapsed.TotalSeconds;
            double dt = now - lastTick;
            lastTick = now;

            if (playing && !paused)
            {
                if (pauseDir != 0)
                {
                    pauseGain = Math.Max(0, Math.Min(1, pauseGain + pauseDir * dt / PauseFadeSeconds));
                    if (pauseDir > 0 && pauseGain >= 1) pauseDir = 0;
                }
                if (fading)
                {
                    fadeElapsed += dt;
                    double t = Math.Min(1, fadeElapsed / fadeLen);
                    ApplyVolumes();
                    int os = other.State;
                    if (t >= 1 || (other.HasPlayed && (os == 1 || os == 8 || os == 10))) FinishFade();
                }

                int st = cur.State;
                double dur = cur.Duration;
                double p = cur.Position;
                int ni = NextIndex(pos);

                if (!fading && cur.HasPlayed && dur > 0 && st == 3 && ni >= 0)
                {
                    double len = Math.Min(CrossfadeSeconds, dur / 2);
                    double trigger = Math.Max(len, 0.12);
                    if (dur - p <= trigger) StartTransition(ni, len);
                }
                else if (!fading)
                {
                    bool ended = cur.HasPlayed && (st == 1 || st == 8 || st == 10);
                    bool failed = !cur.HasPlayed && cur.Started && (DateTime.Now - cur.StartRequested).TotalSeconds > 6;
                    if (failed)
                    {
                        status.Text = "Datei konnte nicht abgespielt werden: " + (cur.Track != null ? cur.Track.FileName : "");
                        errorUntil = DateTime.Now.AddSeconds(8);
                    }
                    if (ended || failed)
                    {
                        if (ni >= 0 && !(failed && queue.Count == 1)) StartTransition(ni, 0);
                        else StopAll();
                    }
                }
                if (!fading) cur.Volume = Master;
                // ausgeblendet: jetzt wirklich anhalten
                if (pauseDir < 0 && pauseGain <= 0) PauseNow();
            }

            // Wellenform/Pegel: nur während der Wiedergabe echte Werte, sonst ausklingen lassen
            float pl = 0, pr = 0;
            if (playing && !paused) meter.Read(out pl, out pr);
            viz.Push(pl, pr);

            // Nächsten Titel vorladen, damit der Start ohne Verzögerung erfolgt
            if (!fading && !other.Started)
            {
                Track nt = (playing || paused) ? NextTrack() : null;
                if (nt != null && other.Track != nt) other.Load(nt);
            }

            UpdateUi();
        }

        // Lange Titel: Schrift schrittweise verkleinern (22 → 14 pt), damit möglichst der ganze Titel sichtbar bleibt
        string fitKey;
        void FitTitle()
        {
            string key = lblNow.Text + "|" + lblNow.Width;
            if (key == fitKey) return;
            fitKey = key;
            float size = 22f;
            while (size > 14f && TextRenderer.MeasureText(lblNow.Text, new Font("Segoe UI", size, FontStyle.Bold)).Width > lblNow.Width) size -= 1f;
            if (Math.Abs(lblNow.Font.Size - size) > 0.1f) lblNow.Font = new Font("Segoe UI", size, FontStyle.Bold);
        }

        // Mischpult: Rolle und Lautstärke beider Decks, Reglerposition (0 = A, 1 = B)
        void UpdateCrossfader(Track nt)
        {
            bool active = playing || paused;
            Func<Deck, int> role = d =>
            {
                if (active && d == cur) return Crossfader.Playing;
                if (active && fading && d == other) return Crossfader.FadingOut;
                if (d.Track != null && nt != null && d.Track == nt) return Crossfader.Cued;
                return Crossfader.Idle;
            };
            Func<Deck, float> vol = d => (active && (d == cur || (fading && d == other))) ? d.CurrentVolume / 100f : 0f;
            Func<Deck, float> sideOf = d => d == deckA ? 0f : 1f;
            float knob = sideOf(cur);
            string status;
            if (fading)
            {
                float t = (float)Math.Max(0, Math.Min(1, fadeLen > 0 ? fadeElapsed / fadeLen : 1));
                knob = sideOf(other) + (sideOf(cur) - sideOf(other)) * t;
                status = "ÜBERBLENDEN " + other.Name + " → " + cur.Name + " · " + Math.Max(0, fadeLen - fadeElapsed).ToString("0.0") + " s";
            }
            else if (paused) status = "PAUSE";
            else if (playing) status = "DECK " + cur.Name + " LÄUFT";
            else status = "BEREIT";
            xfader.SetState(deckA.Track != null ? deckA.Track.Title : "", role(deckA), vol(deckA),
                            deckB.Track != null ? deckB.Track.Title : "", role(deckB), vol(deckB), knob, status);
        }

        void UpdateNowPanel(Track nowT, Track nt)
        {
            NowState s = new NowState();
            s.Current = nowT; s.Next = nt; s.HasNext = nt != null;
            s.Playing = playing && !paused; s.Paused = paused; s.Fading = fading;
            s.Repeat = chkRepeat.Checked; s.Count = queue.Count;
            s.Index = (playing || paused) ? pos : (pos >= 0 && pos < queue.Count ? pos : -1);
            double remain = 0;
            if (playing || paused)
            {
                double dur = cur.Duration, p = cur.Position;
                if (dur <= 0 && cur.Track != null) dur = cur.Track.Duration;
                remain = Math.Max(0, dur - p);
                if (fading)
                {
                    s.Countdown = Math.Max(0, fadeLen - fadeElapsed);
                    s.Progress = fadeLen > 0 ? fadeElapsed / fadeLen : 1;
                }
                else
                {
                    // gleiche Rechnung wie in Tick(): Überblendung startet "trigger" Sekunden vor Titelende
                    double len = Math.Min(CrossfadeSeconds, dur / 2), trigger = Math.Max(len, 0.12);
                    double until = s.HasNext ? dur - trigger : dur;
                    s.Countdown = Math.Max(0, until - p);
                    s.Progress = until > 0 ? p / until : 0;
                }
            }
            else if (nowT != null) remain = nowT.Duration;
            // Restzeit Playlist: laufender Titel + alle folgenden bis zum Listenende
            double left = remain;
            int start = (playing || paused) ? pos + 1 : Math.Max(0, pos) + (nowT != null ? 1 : 0);
            for (int i = Math.Max(0, start); i < queue.Count; i++) left += queue[i].Duration;
            s.PlaylistLeft = left;
            now.SetState(s);
        }

        static string Fmt(double s)
        {
            if (s < 0 || double.IsNaN(s)) s = 0;
            int t = (int)s;
            return t >= 3600 ? string.Format("{0}:{1:00}:{2:00}", t / 3600, (t / 60) % 60, t % 60) : string.Format("{0}:{1:00}", t / 60, t % 60);
        }

        static void SetText(Control c, string s) { if (c.Text != s) c.Text = s; }

        Track CurrentDisplayTrack() { return (playing || paused) ? cur.Track : (pos >= 0 && pos < queue.Count ? queue[pos] : null); }

        void UpdateUi()
        {
            Track nowT = CurrentDisplayTrack();
            if (nowT != null)
            {
                SetText(lblNow, nowT.Title);
                FitTitle();
                SetText(lblArtist, string.IsNullOrEmpty(nowT.Artist) ? " " : nowT.Artist);
            }
            else
            {
                SetText(lblNow, library.Count == 0 ? "Kein Ordner geladen" : "–");
                SetText(lblArtist, library.Count == 0 ? "Ordner wählen oder per Drag & Drop hineinziehen" : " ");
            }
            SetText(lblNowCap, paused ? "PAUSIERT" : playing ? (fading ? "JETZT LÄUFT  ·  ÜBERBLENDUNG" : "JETZT LÄUFT") : "BEREIT");
            Track nt = NextTrack();
            SetText(lblNext, nt != null ? nt.Display : "– Ende der Playlist –");
            info.SetTracks(nowT, nt, (playing || paused) ? cur.Duration : 0);
            // Cover/Album online nachschlagen: erst wenn ein Titel läuft bzw. als Nächstes dran ist
            if (playing || paused) { OnlineLookup.Request(nowT, true); OnlineLookup.Request(nt, false); }
            UpdateNowPanel(nowT, nt);
            UpdateCrossfader(nt);
            // aktiven Zustand farbig hervorheben
            bool pausing = paused || pauseDir < 0;
            Color playBg = playing && !pausing ? Accent : Bg, pauseBg = pausing ? Accent : Bg;
            if (btnPlay.BackColor != playBg) btnPlay.BackColor = playBg;
            if (btnPause.BackColor != pauseBg) btnPause.BackColor = pauseBg;

            string title = nowT != null && (playing || paused) ? nowT.Display + " – PartyPlayer" : "PartyPlayer";
            if (Text != title) Text = title;

            if (playing || paused)
            {
                double d = cur.Duration, p = cur.Position;
                if (!seek.Dragging)
                {
                    seek.Maximum = d; seek.Value = p;
                    // Überblend-Zonen markieren: Ende = gleiche Rechnung wie in Tick(). Anfang folgt ebenfalls der aktuellen
                    // Einstellung (beide Zonen gleich breit), sofern der Titel mit einer Überblendung gestartet ist
                    double len = Math.Min(CrossfadeSeconds, d / 2);
                    seek.FadeOutStart = NextTrack() != null && d > 0 ? d - Math.Max(len, 0.12) : -1;
                    seek.FadeInEnd = fadeInLen > 0 ? (fadeInManual ? Math.Min(SkipFadeSeconds, d / 2) : len) : 0;
                    seek.Invalidate();
                }
                SetText(lblElapsed, Fmt(seek.Dragging ? p : p));
                SetText(lblRemain, "-" + Fmt(d - p));
            }
            else
            {
                if (seek.Maximum != 0 || seek.Value != 0) { seek.Maximum = 0; seek.Value = 0; seek.Invalidate(); }
                SetText(lblElapsed, "0:00");
                SetText(lblRemain, "-0:00");
            }

            if (scanning) return;
            string s = library.Count + " Titel";
            if (folder != null) s += "  ·  " + folder + (chkRecursive.Checked ? "  (inkl. Unterordner)" : "");
            if (DateTime.Now < errorUntil) return;
            if (status.Text != s) status.Text = s;
        }

        // ---------------- Tastatur / Medientasten
        protected override void OnKeyDown(KeyEventArgs e)
        {
            bool inInput = ActiveControl is NumericUpDown || ActiveControl is ComboBox || ActiveControl is TrackBar;
            if (e.KeyCode == Keys.Space && !inInput) { PlayPause(); e.Handled = true; e.SuppressKeyPress = true; }
            else if (e.KeyCode == Keys.MediaPlayPause) { PlayPause(); e.Handled = true; }
            else if (e.KeyCode == Keys.MediaNextTrack || (e.Control && e.KeyCode == Keys.Right)) { Next(); e.Handled = true; }
            else if (e.KeyCode == Keys.MediaPreviousTrack || (e.Control && e.KeyCode == Keys.Left)) { Prev(); e.Handled = true; }
            else if (e.KeyCode == Keys.MediaStop) { StopAll(); e.Handled = true; }
            base.OnKeyDown(e);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            // Globale Medientasten (funktionieren auch, wenn das Fenster nicht im Vordergrund ist)
            RegisterHotKey(Handle, 1, 0, 0xB3); // Play/Pause
            RegisterHotKey(Handle, 2, 0, 0xB0); // Next
            RegisterHotKey(Handle, 3, 0, 0xB1); // Prev
            RegisterHotKey(Handle, 4, 0, 0xB2); // Stop
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0312)
            {
                switch (m.WParam.ToInt32())
                {
                    case 1: PlayPause(); break;
                    case 2: Next(); break;
                    case 3: Prev(); break;
                    case 4: StopAll(); break;
                }
            }
            base.WndProc(ref m);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            timer.Stop();
            for (int i = 1; i <= 4; i++) UnregisterHotKey(Handle, i);
            if (folder != null) settings.Set("Folder", folder);
            settings.Set("Recursive", chkRecursive.Checked);
            settings.Set("Shuffle", chkShuffle.Checked);
            settings.Set("Repeat", chkRepeat.Checked);
            settings.Set("OnlineCovers", chkOnline.Checked);
            settings.Set("Order", cmbOrder.SelectedIndex);
            settings.Set("Crossfade", numFade.Value);
            settings.Set("SkipFade", numSkipFade.Value);
            settings.Set("Volume", volume.Value);
            if (WindowState == FormWindowState.Normal) { settings.Set("Width", Width); settings.Set("Height", Height); }
            settings.Save();
            cur.Dispose(); other.Dispose();
            base.OnFormClosing(e);
        }
    }
}
