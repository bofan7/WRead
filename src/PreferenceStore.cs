using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using System.Xml.Serialization;
using System.Threading;

namespace WRead {
    public class BookmarkNote {
        public int Page;
        public string Text, Quote;
    }
    public class ReadingStyle {
        public int Zoom, Layout, FontSize, Width, Paragraph;
        public bool Serif, Kai;
        public double LineHeight;
        public string Family;
    }
    public partial class Preferences {
        public int TextWidth = 640, ParagraphGap;
        static readonly XmlSerializer Serializer = new XmlSerializer(typeof(Preferences));
        XElement baseline;

        static XElement Snapshot(Preferences value) {
            var doc = new XDocument();
            using (var writer = doc.CreateWriter()) Serializer.Serialize(writer, value);
            return doc.Root;
        }
        static Preferences LoadFile(string file) {
            try {
                using (var stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                    return (Preferences)Serializer.Deserialize(stream);
            } catch (FileNotFoundException) { return null; }
              catch (DirectoryNotFoundException) { return null; }
              catch (InvalidOperationException) { return null; }
        }
        // Merge only edits since this window's own last save. Keep live History
        // references intact so a background save cannot detach the active tab.
        static void MergeFields(XElement disk, XElement before, XElement local, params string[] skip) {
            foreach (var name in before.Elements().Concat(local.Elements()).Select(e=>e.Name).Distinct()) {
                if (skip.Contains(name.LocalName) || XNode.DeepEquals(before.Element(name), local.Element(name))) continue;
                if (disk.Element(name) != null) disk.Element(name).Remove();
                if (local.Element(name) != null) disk.Add(local.Element(name));
            }
        }
        static void MergeList(XElement disk, XElement before, XElement local, Func<XElement,string> key) {
            var old = before.Elements().ToLookup(key);
            var now = local.Elements().ToLookup(key);
            foreach (var item in disk.Elements().ToList())
                if (old.Contains(key(item)) && !now.Contains(key(item))) item.Remove();
            foreach (var item in local.Elements()) {
                string id = key(item);
                if (XNode.DeepEquals(old[id].FirstOrDefault(), item)) continue;
                disk.Elements().Where(x=>key(x)==id).Remove();
                disk.Add(item);
            }
        }
        static XElement Merge(XElement disk, XElement before, XElement local) {
            MergeFields(disk, before, local, "Recent", "ReadingSeconds", "ReadingDay");
            string day = (string)local.Element("ReadingDay");
            string previousDay = (string)disk.Element("ReadingDay");
            if (day != null && String.CompareOrdinal(day, previousDay) >= 0) {
                double delta = (double)local.Element("ReadingSeconds");
                if (day == (string)before.Element("ReadingDay")) delta -= (double)before.Element("ReadingSeconds");
                disk.SetElementValue("ReadingDay", day);
                disk.SetElementValue("ReadingSeconds", (day == previousDay ? (double)disk.Element("ReadingSeconds") : 0) + Math.Max(0,delta));
            }
            var recent = disk.Element("Recent");
            Func<XElement,string> path = x=>(string)x.Element("Path") ?? "";
            var comparer = Path.DirectorySeparatorChar == '\\' ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            var old = before.Element("Recent").Elements().ToLookup(path, comparer);
            var saved = recent.Elements().ToLookup(path, comparer);
            var head = local.Element("Recent").Elements().FirstOrDefault();
            foreach (var entry in local.Element("Recent").Elements().Reverse()) {
                var prior = old[path(entry)].FirstOrDefault();
                var target = saved[path(entry)].FirstOrDefault();
                bool active = entry == head && (prior == null || prior != before.Element("Recent").Elements().FirstOrDefault());
                if (!active && XNode.DeepEquals(prior, entry)) continue;
                if (target == null) { recent.AddFirst(entry); continue; }
                if (prior == null) prior = new XElement("History",new XElement("Marks"),new XElement("Notes"),
                    new XElement("Page",0),new XElement("Offset",0),new XElement("Character",-1));
                // The page, vertical fraction and text position describe one location.
                // Copy them together even if one field happens to equal the old value.
                string[] location = { "Page", "Offset", "Character" };
                if (location.Any(name => !XNode.DeepEquals(prior.Element(name), entry.Element(name))))
                    foreach (string name in location) target.SetElementValue(name, entry.Element(name).Value);
                MergeFields(target,prior,entry,"Marks","Notes","Page","Offset","Character");
                MergeList(target.Element("Marks"),prior.Element("Marks"),entry.Element("Marks"),x=>x.Value);
                MergeList(target.Element("Notes"),prior.Element("Notes"),entry.Element("Notes"),x=>(string)x.Element("Page"));
                // A deleted bookmark also drops its note, even if another window
                // edited that note while the deletion was being saved.
                var marked = target.Element("Marks").Elements().Select(x=>x.Value).ToLookup(x=>x);
                target.Element("Notes").Elements().Where(x=>!marked.Contains((string)x.Element("Page"))).Remove();
                if (active) { target.Remove(); recent.AddFirst(target); }
            }
            return disk;
        }
        public void Save() {
            Directory.CreateDirectory(DirectoryPath);
            string file = Path.Combine(DirectoryPath, "reader.xml");
            string backup = file + ".bak";
            string tmp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (var gate = new Mutex(false, "WReadPreferencesV1")) {
                try {
                    if (!gate.WaitOne(2000)) throw new IOException("WRead settings are busy.");
                } catch (AbandonedMutexException) { }
                try {
                    var local = Snapshot(this);
                    var latest = LoadFile(file);
                    var valid = latest ?? LoadFile(backup);
                    if (valid == null && (File.Exists(file) || File.Exists(backup)))
                        throw new InvalidDataException(Lang.L("阅读记录和备份均无法读取，已保留原文件。","Could not read settings or backup. Both files were preserved."));
                    var output = valid == null ? local : Merge(Snapshot(valid), baseline ?? Snapshot(new Preferences()), local);
                    if (valid != null && XNode.DeepEquals(local,baseline) && latest != null) return;
                    output.Save(tmp);
                    if (File.Exists(file)) File.Replace(tmp, file, latest != null ? backup : null);
                    else File.Move(tmp, file);
                    baseline = local;
                    if (!File.Exists(backup)) File.Copy(file, backup);
                } finally {
                    gate.ReleaseMutex();
                    if (File.Exists(tmp)) File.Delete(tmp);
                }
            }
        }
    }
}
