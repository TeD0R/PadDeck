// PadDeck - Xbox pads as controllers for the 4 decks of Traktor Pro.
// Sends MIDI to a virtual port. The Traktor mapping is generated from the action
// table (PadDeck --make-tsi), so the two always match.
// Keymap.cs: which button does what. Mapper.cs: pad logic. Actions.cs: the Traktor commands.
//
// This file is the command line, shared by both builds. The class Host is the platform part:
//   Windows.cs        build.bat: XInput and Raw Input, C# 5, nothing to install
//   portable/Host.cs  portable/PadDeck.csproj: SDL3, for macOS and Linux (.NET 10)
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace PadDeck
{
    interface IMidiPort : ISink
    {
        bool IsOpen { get; }
        bool Open(string name);
        void Close();
        string Waiting(string name);      // what to tell the user while Open keeps failing
    }

    class PrintSink : ISink
    {
        public bool Send(int status, int data1, int data2)
        {
            string kind = (status & 0xF0) == 0x90 ? "on " : (status & 0xF0) == 0x80 ? "off" : "cc " + data2;
            Console.WriteLine("  midi " + kind + " " + Actions.Describe(status, data1));
            return true;
        }
    }

    // Remembers which side each pad is on, across restarts.
    static class SidesFile
    {
        public static void Attach(Hub hub, string path)
        {
            if (File.Exists(path))
                foreach (var line in File.ReadAllLines(path))
                {
                    int eq = line.LastIndexOf('=');
                    Side side;
                    if (eq > 0 && Enum.TryParse(line.Substring(eq + 1), out side)) hub.Saved[line.Substring(0, eq)] = side;
                }
            hub.Save = delegate
            {
                var lines = new List<string>();
                foreach (var kv in hub.Saved) lines.Add(kv.Key + "=" + kv.Value);
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    File.WriteAllLines(path, lines.ToArray());
                }
                catch (IOException e) { Console.WriteLine("Could not save sides: " + e.Message); }
            };
        }
    }

    static class Program
    {
        public static volatile bool Running = true;
        public static int UiPort = 8765;          // the web UI: http://localhost:8765/
        public static bool UiOff, UiOpen;

        static int Main(string[] args)
        {
            string port = "PadDeck";
            int seconds = 0;
            bool dry = false;
            var utf8 = new UTF8Encoding(false);
            for (int i = 0; i < args.Length; i++)
            {
                bool more = i + 1 < args.Length;
                if (args[i] == "--dry-run") dry = true;
                else if (args[i] == "--port" && more) port = args[++i];
                else if (args[i] == "--seconds" && more) seconds = int.Parse(args[++i]);
                else if (args[i] == "--ui-port" && more) UiPort = int.Parse(args[++i]);
                else if (args[i] == "--no-ui") UiOff = true;
                else if (args[i] == "--open") UiOpen = true;
                else if (args[i] == "--make-tsi" && more) { File.WriteAllText(args[++i], Tsi.Build(port), utf8); return 0; }
                else if (args[i] == "--cheatsheet" && more) { File.WriteAllText(args[++i], Keymap.CheatSheet(), utf8); return 0; }
                else if (args[i] == "--checklist" && more) { File.WriteAllText(args[++i], Keymap.Checklist(), utf8); return 0; }
                else if (args[i] == "--selftest") return SelfTest.Run();
                else if (!Host.Option(args[i]))
                {
                    Console.WriteLine("Options: --port NAME  --dry-run  --seconds N  --ui-port N  --no-ui  --open  --make-tsi FILE  --cheatsheet FILE  --checklist FILE  --selftest" + Host.OptionHelp);
                    return 1;
                }
            }
            bool first;
            using (var mutex = new Mutex(true, "PadDeck-single-instance", out first))
            {
                if (!first) { Console.WriteLine("PadDeck is already running in another window."); return 1; }
                // Catching here guarantees Run's clean-up (release everything) happens after an error.
                try { Host.Run(port, dry, seconds); }
                catch (Exception e) { Console.WriteLine("PadDeck stopped: " + e); return 1; }
            }
            return 0;
        }
    }
}
