// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

// Hevc2Gif : conversion de vidéos en GIF, WebP animé ou WebM par lot, glisser-déposer puis « Lancer ».
// Compilation : build.bat (csc du .NET Framework 4, C# 5). Dépend de ffmpeg, et de gifsicle pour l'allègement (facultatif).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("Hevc2Gif")]
[assembly: System.Reflection.AssemblyProduct("Hevc2Gif")]
[assembly: System.Reflection.AssemblyVersion("1.3.0.0")]

namespace Hevc2Gif
{
    static class Program
    {
        [DllImport("user32.dll")]
        static extern bool SetProcessDPIAware();

        [STAThread]
        static void Main(string[] args)
        {
            for (int i = 0; i + 1 < args.Length; i++)
                if (args[i] == "--lang") Lang.French = args[i + 1].StartsWith("fr", StringComparison.OrdinalIgnoreCase);
            SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm(args));
        }
    }

    // Langue de l'interface : français si Windows est en français, anglais sinon.
    // « --lang fr » ou « --lang en » sur la ligne de commande force le choix.
    static class Lang
    {
        public static bool French = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "fr";

        public static string T(string french, string english) { return French ? french : english; }

        // Format des nombres : 1,46 Mo en français, 1.46 MB en anglais.
        public static CultureInfo Culture { get { return CultureInfo.GetCultureInfo(French ? "fr-FR" : "en-US"); } }

        // Marque du pluriel : « 0 fichier » en français, « 0 files » en anglais.
        public static string S(int count) { return (French ? count > 1 : count != 1) ? "s" : ""; }
    }

    enum JobState { Pending, Running, Done, Failed }

    class Job
    {
        public string Path;
        public long SourceSize;
        public long GifSize;
        public string GifPath;
        public string Error;
        public JobState State;
        public ListViewItem Item;
    }

    class Preset
    {
        public string Label;
        public string PaletteGen;
        public string PaletteUse;
        public Preset(string label, string gen, string use) { Label = label; PaletteGen = gen; PaletteUse = use; }
        public override string ToString() { return Label; }
    }

    // Réglages figés au moment du clic sur « Lancer », lus par les threads de conversion.
    class RunOptions
    {
        public int Width;            // 0 = largeur d'origine
        public double Fps;           // 0 = cadence d'origine
        public int Format;           // index dans FormatLabels
        public int Quality;          // index dans Presets
        public Preset Preset;
        public string OutputDir;     // null = à côté de chaque vidéo
        public bool Overwrite;
        public string Ffmpeg;
        public string Ffprobe;
        public string Gifsicle;      // null = pas de compression
        public HashSet<string> Sources;  // toutes les vidéos de la liste, à ne jamais écraser
        public int Lossy;            // niveau --lossy de gifsicle, 0 = pas de compression
    }

    class MainForm : Form
    {
        static readonly string[] VideoExtensions = {
            ".mp4", ".mov", ".mkv", ".m4v", ".webm", ".avi", ".ts", ".mts", ".m2ts", ".wmv", ".hevc", ".h265", ".265"
        };

        // Les libellés dépendent de la langue, fixée dans Main avant la création de la fenêtre :
        // ce sont donc des champs d'instance, pas des champs statiques.
        readonly Preset[] Presets = {
            new Preset(Lang.T("Maximale", "Maximum"), "stats_mode=full", "dither=sierra2_4a:diff_mode=rectangle"),
            new Preset(Lang.T("Équilibrée", "Balanced"), "stats_mode=diff", "dither=bayer:bayer_scale=5:diff_mode=rectangle"),
            new Preset(Lang.T("Légère", "Smallest"), "stats_mode=diff", "dither=none:diff_mode=rectangle")
        };

        // Compression gifsicle (--lossy) : à 20 le rendu reste propre, au-delà des traînées apparaissent sur les fonds unis.
        readonly string[] CompressionLabels = {
            Lang.T("Aucune", "None"), Lang.T("Légère", "Light"), Lang.T("Moyenne", "Medium"), Lang.T("Forte", "Strong")
        };
        static readonly int[] CompressionLevels = { 0, 20, 40, 80 };

        // Formats de sortie. GIF et WebP sont des images animées (balise <img>), WebM est une vidéo (balise <video>).
        const int FormatGif = 0, FormatWebp = 1, FormatWebm = 2;
        readonly string[] FormatLabels = { "GIF", Lang.T("WebP animé", "Animated WebP"), Lang.T("WebM (vidéo)", "WebM (video)") };
        static readonly string[] FormatExtensions = { ".gif", ".webp", ".webm" };
        // Équivalents des trois niveaux de qualité hors GIF : qualité libwebp (plus haut = mieux), crf VP9 (plus bas = mieux).
        static readonly int[] WebpQuality = { 90, 80, 65 };
        static readonly int[] WebmCrf = { 24, 32, 40 };

        // Au-delà de 50 images/s, un GIF tombe sous 2 centièmes par image et les navigateurs le ralentissent :
        // « Originale » est donc plafonnée à 50 pour le GIF, et libre pour WebP et WebM.
        const double GifMaxFps = 50;
        readonly string[] FpsChoices = { Original, "50", "30", "25", "20", "15", "12", "10" };
        readonly string[] WidthChoices = { Original, "1920", "1280", "1000", "800", "640", "480", "320" };

        static string Original { get { return Lang.T("Originale", "Original"); } }
        static string Waiting { get { return Lang.T("En attente", "Queued"); } }
        static string Stopped { get { return Lang.T("Arrêté", "Stopped"); } }
        static string Converting { get { return Lang.T("Conversion…", "Converting…"); } }

        // « Originale » ou « Original », quelle que soit la langue dans laquelle le réglage a été enregistré.
        static bool IsOriginal(string text)
        {
            return text.StartsWith("orig", StringComparison.OrdinalIgnoreCase);
        }

        // Chaîne de conversion HDR (PQ / HLG) vers SDR, sans quoi les couleurs sortent délavées.
        const string HdrToSdr = "zscale=t=linear:npl=100,format=gbrpf32le,zscale=p=bt709,tonemap=tonemap=hable:desat=0,zscale=t=bt709:m=bt709:r=tv,format=yuv420p";

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        readonly List<Job> jobs = new List<Job>();
        readonly HashSet<string> known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly List<Process> running = new List<Process>();
        readonly HashSet<string> reservedOutputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly object sync = new object();

        ListView list;
        Label hint;
        ComboBox formatBox, widthBox, fpsBox, qualityBox, compressionBox;
        CheckBox overwriteBox;
        Label outputLabel, statusLabel;
        Button outputButton, outputResetButton, addButton, clearButton, goButton;
        ProgressBar progress;

        string outputDir;
        string gifsiclePath;
        string savedCompression = "1";
        volatile bool cancel;
        bool busy;
        int doneCount, totalCount;
        Stopwatch watch;

        // Option de test « --simuler-ffmpeg-absent » : fait comme si ffmpeg manquait jusqu'à la fin d'une tentative d'installation.
        static bool simulateMissingFfmpeg;
        bool installing;

        readonly bool autoStart;
        readonly string shotPath;

        public MainForm(string[] args)
        {
            var startFiles = new List<string>();
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--go") autoStart = true;
                else if (args[i] == "--simuler-ffmpeg-absent") simulateMissingFfmpeg = true;
                else if (args[i] == "--shot" && i + 1 < args.Length) shotPath = args[++i];
                else if (args[i] == "--lang" && i + 1 < args.Length) i++;   // déjà lu dans Main
                else startFiles.Add(args[i]);
            }

            BuildUi();
            LoadSettings();
            if (startFiles.Count > 0) AddPaths(startFiles.ToArray());
            UpdateIdleStatus();

            Shown += delegate
            {
                if (autoStart) Start();
                else if (shotPath != null) DelayedShot();
                else CheckFfmpeg(false);
            };
        }

        // ---------------------------------------------------------------- interface

        void BuildUi()
        {
            Text = "Hevc2Gif";
            Font = new Font("Segoe UI", 9f);
            AutoScaleDimensions = new SizeF(96f, 96f);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(920, 540);
            MinimumSize = new Size(640, 400);
            StartPosition = FormStartPosition.CenterScreen;
            AllowDrop = true;
            KeyPreview = true;

            list = new ListView();
            list.View = View.Details;
            list.FullRowSelect = true;
            list.HideSelection = false;
            list.Dock = DockStyle.Fill;
            list.BorderStyle = BorderStyle.None;
            list.HeaderStyle = ColumnHeaderStyle.Nonclickable;
            list.ShowItemToolTips = true;
            list.Columns.Add(Lang.T("Vidéo", "Video"), 300);
            list.Columns.Add("Source", 90, HorizontalAlignment.Right);
            list.Columns.Add(Lang.T("Résultat", "Result"), 90, HorizontalAlignment.Right);
            list.Columns.Add(Lang.T("État", "Status"), 240);
            list.DoubleClick += delegate { OpenSelected(); };
            list.Resize += delegate { FitColumns(); };

            hint = new Label();
            hint.Text = Lang.T("Glisse tes vidéos ou tes dossiers ici\r\n(ou clique pour en choisir)",
                "Drop your videos or folders here\r\n(or click to choose some)");
            hint.TextAlign = ContentAlignment.MiddleCenter;
            hint.ForeColor = SystemColors.GrayText;
            hint.BackColor = SystemColors.Window;
            hint.Font = new Font("Segoe UI", 12f);
            hint.Dock = DockStyle.Fill;
            hint.Cursor = Cursors.Hand;
            hint.Click += delegate { Browse(); };

            var listHost = new Panel();
            listHost.Dock = DockStyle.Fill;
            listHost.Controls.Add(hint);
            listHost.Controls.Add(list);
            list.Visible = false;

            // Ligne 1 : réglages
            formatBox = NewCombo(FormatLabels, 112, false);
            formatBox.SelectedIndexChanged += delegate { UpdateCompressionAvailability(); };
            widthBox = NewCombo(WidthChoices, 92, true);
            fpsBox = NewCombo(FpsChoices, 92, false);
            qualityBox = new ComboBox();
            qualityBox.DropDownStyle = ComboBoxStyle.DropDownList;
            qualityBox.Width = 110;
            qualityBox.Items.AddRange(Presets);
            qualityBox.Margin = new Padding(0, 3, 14, 3);

            gifsiclePath = FindTool("gifsicle");
            compressionBox = new ComboBox();
            compressionBox.DropDownStyle = ComboBoxStyle.DropDownList;
            compressionBox.Width = 118;
            compressionBox.Margin = new Padding(0, 3, 0, 3);
            if (gifsiclePath != null) compressionBox.Items.AddRange(CompressionLabels);
            else
            {
                compressionBox.Items.Add(Lang.T("gifsicle absent", "gifsicle missing"));
                compressionBox.Enabled = false;
            }

            overwriteBox = new CheckBox();
            overwriteBox.Text = Lang.T("Remplacer les fichiers existants", "Overwrite existing files");
            overwriteBox.AutoSize = true;
            overwriteBox.Checked = true;
            overwriteBox.Margin = new Padding(12, 0, 6, 0);
            overwriteBox.Anchor = AnchorStyles.Right;

            var row1 = NewRow();
            row1.Controls.Add(NewCaption("Format"));
            row1.Controls.Add(formatBox);
            row1.Controls.Add(NewCaption(Lang.T("Largeur", "Width")));
            row1.Controls.Add(widthBox);
            row1.Controls.Add(NewCaption(Lang.T("Images/s", "Frames/s")));
            row1.Controls.Add(fpsBox);
            row1.Controls.Add(NewCaption(Lang.T("Qualité", "Quality")));
            row1.Controls.Add(qualityBox);
            row1.Controls.Add(NewCaption("Compression"));
            row1.Controls.Add(compressionBox);

            // Ligne 2 : dossier de sortie
            outputLabel = new Label();
            outputLabel.AutoSize = false;
            outputLabel.AutoEllipsis = true;
            outputLabel.TextAlign = ContentAlignment.MiddleLeft;
            outputLabel.Dock = DockStyle.Fill;

            outputButton = NewButton(Lang.T("Choisir…", "Browse…"));
            outputButton.Click += delegate { ChooseOutput(); };
            outputResetButton = NewButton(Lang.T("À côté des vidéos", "Next to the videos"));
            outputResetButton.Click += delegate { outputDir = null; UpdateOutputLabel(); };

            var row2 = new TableLayoutPanel();
            row2.Dock = DockStyle.Top;
            row2.AutoSize = true;
            row2.ColumnCount = 5;
            row2.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            row2.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            row2.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            row2.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            row2.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var outCaption = NewCaption(Lang.T("Sortie", "Output"));
            outCaption.Margin = new Padding(0, 0, 6, 0);
            outCaption.Anchor = AnchorStyles.Left;
            row2.Controls.Add(outCaption, 0, 0);
            row2.Controls.Add(outputLabel, 1, 0);
            row2.Controls.Add(overwriteBox, 2, 0);
            row2.Controls.Add(outputButton, 3, 0);
            row2.Controls.Add(outputResetButton, 4, 0);

            // Ligne 3 : état et actions
            statusLabel = new Label();
            statusLabel.AutoSize = false;
            statusLabel.AutoEllipsis = true;
            statusLabel.TextAlign = ContentAlignment.MiddleLeft;
            statusLabel.Dock = DockStyle.Fill;

            addButton = NewButton(Lang.T("Ajouter…", "Add…"));
            addButton.Click += delegate { Browse(); };
            clearButton = NewButton(Lang.T("Vider la liste", "Clear list"));
            clearButton.Click += delegate { ClearList(); };
            goButton = NewButton(Lang.T("Lancer", "Start"));
            goButton.Font = new Font(Font, FontStyle.Bold);
            goButton.MinimumSize = new Size(130, 34);
            goButton.Click += delegate { if (busy) Stop(); else Start(); };

            var row3 = new TableLayoutPanel();
            row3.Dock = DockStyle.Top;
            row3.AutoSize = true;
            row3.ColumnCount = 4;
            row3.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            row3.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            row3.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            row3.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            row3.Controls.Add(statusLabel, 0, 0);
            row3.Controls.Add(addButton, 1, 0);
            row3.Controls.Add(clearButton, 2, 0);
            row3.Controls.Add(goButton, 3, 0);
            foreach (Control c in new Control[] { addButton, clearButton, goButton }) c.Anchor = AnchorStyles.Right;

            progress = new ProgressBar();
            progress.Dock = DockStyle.Top;
            progress.Height = 6;
            progress.Style = ProgressBarStyle.Continuous;

            var bottom = new Panel();
            bottom.Dock = DockStyle.Bottom;
            bottom.AutoSize = true;
            bottom.Padding = new Padding(12, 10, 12, 10);
            // Dock = Top empile du dernier ajouté (en haut) au premier (en bas).
            bottom.Controls.Add(row3);
            bottom.Controls.Add(NewSpacer(8));
            bottom.Controls.Add(row2);
            bottom.Controls.Add(NewSpacer(4));
            bottom.Controls.Add(row1);

            var separator = new Panel();
            separator.Dock = DockStyle.Bottom;
            separator.Height = 1;
            separator.BackColor = SystemColors.ControlLight;

            Controls.Add(listHost);
            Controls.Add(progress);
            Controls.Add(separator);
            Controls.Add(bottom);
            progress.Dock = DockStyle.Bottom;

            AcceptButton = goButton;

            foreach (Control c in new Control[] { this, list, hint })
            {
                c.AllowDrop = true;
                c.DragEnter += OnDragEnter;
                c.DragDrop += OnDragDrop;
            }

            KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Delete && !busy && list.Focused) RemoveSelected();
            };
            FormClosing += delegate
            {
                if (busy) Stop();
                SaveSettings();
            };
        }

        ComboBox NewCombo(string[] items, int width, bool editable)
        {
            var box = new ComboBox();
            box.DropDownStyle = editable ? ComboBoxStyle.DropDown : ComboBoxStyle.DropDownList;
            box.Width = width;
            box.Items.AddRange(items);
            box.Margin = new Padding(0, 3, 14, 3);
            return box;
        }

        Label NewCaption(string text)
        {
            var label = new Label();
            label.Text = text;
            label.AutoSize = true;
            label.Margin = new Padding(0, 7, 6, 0);
            return label;
        }

        Button NewButton(string text)
        {
            var button = new Button();
            button.Text = text;
            button.AutoSize = true;
            button.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            button.Padding = new Padding(8, 2, 8, 2);
            button.Margin = new Padding(6, 0, 0, 0);
            button.UseVisualStyleBackColor = true;
            return button;
        }

        FlowLayoutPanel NewRow()
        {
            var row = new FlowLayoutPanel();
            row.Dock = DockStyle.Top;
            row.AutoSize = true;
            row.WrapContents = true;
            return row;
        }

        Panel NewSpacer(int height)
        {
            var spacer = new Panel();
            spacer.Dock = DockStyle.Top;
            spacer.Height = height;
            return spacer;
        }

        void FitColumns()
        {
            if (list.Columns.Count < 4) return;
            float scale = CurrentDpi() / 96f;
            int size = (int)(90 * scale), state = (int)(230 * scale);
            list.Columns[1].Width = size;
            list.Columns[2].Width = size;
            list.Columns[3].Width = state;
            int rest = list.ClientSize.Width - 2 * size - state - 2;
            list.Columns[0].Width = Math.Max((int)(140 * scale), rest);
        }

        int CurrentDpi()
        {
            using (Graphics g = CreateGraphics()) return (int)g.DpiX;
        }

        // ---------------------------------------------------------------- liste

        void OnDragEnter(object sender, DragEventArgs e)
        {
            e.Effect = !busy && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        }

        void OnDragDrop(object sender, DragEventArgs e)
        {
            if (busy) return;
            var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (paths != null) AddPaths(paths);
        }

        void Browse()
        {
            if (busy) return;
            using (var dialog = new OpenFileDialog())
            {
                dialog.Multiselect = true;
                dialog.Title = Lang.T("Vidéos à convertir", "Videos to convert");
                dialog.Filter = Lang.T("Vidéos", "Videos") + "|*" + string.Join(";*", VideoExtensions) + "|" + Lang.T("Tous les fichiers", "All files") + "|*.*";
                if (dialog.ShowDialog(this) == DialogResult.OK) AddPaths(dialog.FileNames);
            }
        }

        static bool IsWebm(string path)
        {
            return string.Equals(System.IO.Path.GetExtension(path), ".webm", StringComparison.OrdinalIgnoreCase);
        }

        static bool IsVideo(string path)
        {
            string ext = System.IO.Path.GetExtension(path);
            return Array.IndexOf(VideoExtensions, ext.ToLowerInvariant()) >= 0;
        }

        void AddPaths(string[] paths)
        {
            var files = new List<string>();
            int ignored = 0, alreadyConverted = 0;
            foreach (string path in paths)
            {
                try
                {
                    if (Directory.Exists(path))
                    {
                        var found = new List<string>();
                        foreach (string file in Directory.GetFiles(path, "*", SearchOption.AllDirectories))
                            if (IsVideo(file)) found.Add(file);
                        var originals = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        foreach (string file in found)
                            if (!IsWebm(file)) originals.Add(System.IO.Path.ChangeExtension(file, null));
                        foreach (string file in found)
                        {
                            if (IsWebm(file) && originals.Contains(System.IO.Path.ChangeExtension(file, null))) alreadyConverted++;
                            else files.Add(file);
                        }
                    }
                    else if (File.Exists(path))
                    {
                        if (IsVideo(path)) files.Add(path); else ignored++;
                    }
                }
                catch (Exception) { ignored++; }
            }
            files.Sort(StringComparer.CurrentCultureIgnoreCase);

            list.BeginUpdate();
            foreach (string file in files)
            {
                string full = System.IO.Path.GetFullPath(file);
                if (!known.Add(full)) continue;
                var job = new Job();
                job.Path = full;
                try { job.SourceSize = new FileInfo(full).Length; } catch (Exception) { }
                var item = new ListViewItem(System.IO.Path.GetFileName(full));
                item.SubItems.Add(FormatSize(job.SourceSize));
                item.SubItems.Add("");
                item.SubItems.Add(Waiting);
                item.ToolTipText = full;
                item.Tag = job;
                job.Item = item;
                jobs.Add(job);
                list.Items.Add(item);
            }
            list.EndUpdate();
            ShowListOrHint();
            FitColumns();
            UpdateIdleStatus();
            if (ignored > 0)
                statusLabel.Text += string.Format(Lang.Culture, Lang.T(" · {0} ignoré{1} (pas une vidéo)", " · {0} skipped (not a video)"), ignored, Lang.S(ignored));
            if (alreadyConverted > 0)
                statusLabel.Text += string.Format(Lang.Culture, Lang.T(" · {0} WebM déjà converti{1} laissé{1} de côté", " · {0} already converted WebM skipped"),
                    alreadyConverted, Lang.S(alreadyConverted));
        }

        void ShowListOrHint()
        {
            bool empty = jobs.Count == 0;
            hint.Visible = empty;
            list.Visible = !empty;
        }

        void RemoveSelected()
        {
            foreach (ListViewItem item in list.SelectedItems)
            {
                var job = (Job)item.Tag;
                jobs.Remove(job);
                known.Remove(job.Path);
                list.Items.Remove(item);
            }
            ShowListOrHint();
            UpdateIdleStatus();
        }

        void ClearList()
        {
            if (busy) return;
            jobs.Clear();
            known.Clear();
            list.Items.Clear();
            progress.Value = 0;
            ShowListOrHint();
            UpdateIdleStatus();
        }

        void OpenSelected()
        {
            if (list.SelectedItems.Count == 0) return;
            var job = (Job)list.SelectedItems[0].Tag;
            if (job.State == JobState.Failed && job.Error != null)
            {
                MessageBox.Show(this, job.Error, System.IO.Path.GetFileName(job.Path), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            string target = job.State == JobState.Done && job.GifPath != null && File.Exists(job.GifPath) ? job.GifPath : job.Path;
            try { Process.Start("explorer.exe", "/select,\"" + target + "\""); } catch (Exception) { }
        }

        void UpdateIdleStatus()
        {
            if (busy) return;
            if (jobs.Count == 0) statusLabel.Text = Lang.T("Aucune vidéo", "No videos");
            else statusLabel.Text = string.Format(Lang.Culture, Lang.T("{0} vidéo{1} · {2}", "{0} video{1} · {2}"), jobs.Count, Lang.S(jobs.Count), FormatSize(TotalSource()));
            goButton.Enabled = jobs.Count > 0 && !installing;
            clearButton.Enabled = jobs.Count > 0;
        }

        long TotalSource()
        {
            long total = 0;
            foreach (Job job in jobs) total += job.SourceSize;
            return total;
        }

        static string FormatSize(long bytes)
        {
            if (bytes <= 0) return "";
            if (bytes < 1024 * 1024) return string.Format(Lang.Culture, Lang.T("{0:N0} Ko", "{0:N0} KB"), Math.Max(1, bytes / 1024.0));
            return string.Format(Lang.Culture, Lang.T("{0:N2} Mo", "{0:N2} MB"), bytes / (1024.0 * 1024.0));
        }

        // ---------------------------------------------------------------- réglages

        string SettingsPath()
        {
            return System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Hevc2Gif.ini");
        }

        void LoadSettings()
        {
            string width = Original;
            fpsBox.SelectedItem = "25";
            qualityBox.SelectedIndex = 1;
            compressionBox.SelectedIndex = gifsiclePath != null ? 1 : 0;
            formatBox.SelectedIndex = FormatGif;
            try
            {
                if (File.Exists(SettingsPath()))
                {
                    foreach (string line in File.ReadAllLines(SettingsPath(), Encoding.UTF8))
                    {
                        int eq = line.IndexOf('=');
                        if (eq <= 0) continue;
                        string key = line.Substring(0, eq).Trim(), value = line.Substring(eq + 1).Trim();
                        if (key == "largeur" && value.Length > 0) width = IsOriginal(value) ? Original : value;
                        else if (key == "ips" && IsOriginal(value)) fpsBox.SelectedIndex = 0;
                        else if (key == "ips" && fpsBox.Items.Contains(value)) fpsBox.SelectedItem = value;
                        else if (key == "format")
                        {
                            int index;
                            if (int.TryParse(value, out index) && index >= 0 && index < FormatLabels.Length) formatBox.SelectedIndex = index;
                        }
                        else if (key == "qualite")
                        {
                            int index;
                            if (int.TryParse(value, out index) && index >= 0 && index < Presets.Length) qualityBox.SelectedIndex = index;
                        }
                        else if (key == "compression" && gifsiclePath == null) savedCompression = value;
                        else if (key == "compression")
                        {
                            int index;
                            if (int.TryParse(value, out index) && index >= 0 && index < CompressionLabels.Length) compressionBox.SelectedIndex = index;
                        }
                        else if (key == "remplacer") overwriteBox.Checked = value != "0";
                        else if (key == "sortie" && value.Length > 0 && Directory.Exists(value)) outputDir = value;
                    }
                }
            }
            catch (Exception) { }
            SetWidthText(width);
            // Une largeur hors liste est perdue quand Windows crée la liste déroulante : on la remet à l'ouverture.
            Load += delegate { SetWidthText(width); };
            UpdateOutputLabel();
        }

        void SetWidthText(string text)
        {
            int index = widthBox.Items.IndexOf(text);
            widthBox.SelectedIndex = index;
            if (index < 0) widthBox.Text = text;
        }

        void SaveSettings()
        {
            try
            {
                // Sans gifsicle la liste est figée sur « Aucune » : on garde alors le choix déjà enregistré.
                string compression = gifsiclePath != null ? compressionBox.SelectedIndex.ToString(Inv) : savedCompression;
                File.WriteAllLines(SettingsPath(), new string[] {
                    "largeur=" + widthBox.Text.Trim(),
                    "ips=" + fpsBox.SelectedItem,
                    "format=" + formatBox.SelectedIndex.ToString(Inv),
                    "qualite=" + qualityBox.SelectedIndex.ToString(Inv),
                    "compression=" + compression,
                    "remplacer=" + (overwriteBox.Checked ? "1" : "0"),
                    "sortie=" + (outputDir ?? "")
                }, Encoding.UTF8);
            }
            catch (Exception) { }
        }

        void ChooseOutput()
        {
            using (var dialog = new FolderBrowserDialog())
            {
                dialog.Description = Lang.T("Dossier où enregistrer les fichiers convertis", "Folder where the converted files are saved");
                if (outputDir != null) dialog.SelectedPath = outputDir;
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    outputDir = dialog.SelectedPath;
                    UpdateOutputLabel();
                }
            }
        }

        void UpdateOutputLabel()
        {
            outputLabel.Text = outputDir ?? Lang.T("À côté de chaque vidéo", "Next to each video");
            outputResetButton.Enabled = outputDir != null;
        }

        // Largeur saisie : « Originale », vide ou 0 = pas de redimensionnement. Renvoie -1 si la saisie est invalide.
        int ParseWidth()
        {
            string text = widthBox.Text.Trim();
            if (text.Length == 0 || IsOriginal(text)) return 0;
            int width;
            if (!int.TryParse(text.Replace("px", "").Trim(), NumberStyles.Integer, Inv, out width)) return -1;
            if (width == 0) return 0;
            return width >= 16 && width <= 7680 ? width : -1;
        }

        // ---------------------------------------------------------------- outils

        static string FindTool(string name)
        {
            if (simulateMissingFfmpeg && name != "gifsicle") return null;
            string exe = name + ".exe";
            var candidates = new List<string>();
            candidates.Add(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, exe));
            string pathVar = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (string dir in pathVar.Split(';'))
            {
                string trimmed = dir.Trim().Trim('"');
                if (trimmed.Length == 0) continue;
                try { candidates.Add(System.IO.Path.Combine(trimmed, exe)); } catch (Exception) { }
            }
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string programs = Environment.GetEnvironmentVariable("ProgramW6432") ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            candidates.Add(System.IO.Path.Combine(local, @"Microsoft\WinGet\Links\" + exe));
            candidates.Add(System.IO.Path.Combine(programs, @"WinGet\Links\" + exe));
            foreach (string candidate in candidates)
            {
                try { if (File.Exists(candidate)) return candidate; } catch (Exception) { }
            }
            // Juste après une installation par winget, le PATH de ce programme n'est pas encore à jour :
            // on va chercher directement dans le dossier du paquet.
            foreach (string packages in new string[] {
                System.IO.Path.Combine(local, @"Microsoft\WinGet\Packages"), System.IO.Path.Combine(programs, @"WinGet\Packages") })
            {
                try
                {
                    if (!Directory.Exists(packages)) continue;
                    foreach (string package in Directory.GetDirectories(packages, "Gyan.FFmpeg*"))
                        foreach (string found in Directory.GetFiles(package, exe, SearchOption.AllDirectories))
                            return found;
                }
                catch (Exception) { }
            }
            return null;
        }

        // Vrai si ffmpeg et ffprobe sont disponibles. Sinon propose de les installer avec winget ;
        // thenStart relance la conversion une fois l'installation terminée.
        bool CheckFfmpeg(bool thenStart)
        {
            if (FindTool("ffmpeg") != null && FindTool("ffprobe") != null) return true;
            if (installing) return false;

            string needed = Lang.T("Hevc2Gif a besoin de ffmpeg pour convertir les vidéos, et il n'est pas installé sur ce PC.",
                "Hevc2Gif needs ffmpeg to convert videos, and it is not installed on this PC.");
            if (FindWinget() == null)
            {
                ShowManualInstall(needed);
                return false;
            }
            DialogResult answer = MessageBox.Show(this,
                needed + "\r\n\r\n"
                + Lang.T("L'installer maintenant ?", "Install it now?") + "\r\n\r\n"
                + Lang.T("Une fenêtre de commande va s'ouvrir le temps du téléchargement (winget install Gyan.FFmpeg), puis se refermer toute seule.",
                    "A command window will open while it downloads (winget install Gyan.FFmpeg), then close by itself."),
                FfmpegMissingTitle, MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer != DialogResult.Yes)
            {
                statusLabel.Text = FfmpegMissingStatus;
                return false;
            }
            InstallFfmpeg(thenStart);
            return false;
        }

        static string FfmpegMissingTitle { get { return Lang.T("ffmpeg manquant", "ffmpeg missing"); } }
        static string FfmpegMissingStatus
        {
            get { return Lang.T("ffmpeg manquant : conversion impossible pour l'instant", "ffmpeg missing: nothing can be converted for now"); }
        }

        static string FindWinget()
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var candidates = new List<string>();
            foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
            {
                string trimmed = dir.Trim().Trim('"');
                if (trimmed.Length == 0) continue;
                try { candidates.Add(System.IO.Path.Combine(trimmed, "winget.exe")); } catch (Exception) { }
            }
            candidates.Add(System.IO.Path.Combine(local, @"Microsoft\WindowsApps\winget.exe"));
            foreach (string candidate in candidates)
            {
                try { if (File.Exists(candidate)) return candidate; } catch (Exception) { }
            }
            return null;
        }

        void InstallFfmpeg(bool thenStart)
        {
            installing = true;
            goButton.Enabled = false;
            statusLabel.Text = Lang.T("Installation de ffmpeg en cours…", "Installing ffmpeg…");

            // --no-upgrade : on installe ce qui manque, on ne met jamais à jour un ffmpeg déjà présent.
            // En cas d'échec la fenêtre reste ouverte (pause) pour laisser lire le message de winget.
            var info = new ProcessStartInfo("cmd.exe",
                "/c title " + Lang.T("Installation de ffmpeg", "Installing ffmpeg")
                + " & winget install --id Gyan.FFmpeg --exact --source winget --no-upgrade || pause");
            info.UseShellExecute = true;

            Task.Factory.StartNew(delegate()
            {
                try
                {
                    using (Process process = Process.Start(info)) process.WaitForExit();
                }
                catch (Exception) { }
            }, TaskCreationOptions.LongRunning).ContinueWith(delegate(Task t)
            {
                Post(delegate { InstallFinished(thenStart); });
            });
        }

        void InstallFinished(bool thenStart)
        {
            installing = false;
            simulateMissingFfmpeg = false;
            UpdateIdleStatus();
            if (FindTool("ffmpeg") != null && FindTool("ffprobe") != null)
            {
                statusLabel.Text = Lang.T("ffmpeg est installé", "ffmpeg is installed");
                Activate();
                if (thenStart) Start();
            }
            else
            {
                statusLabel.Text = FfmpegMissingStatus;
                ShowManualInstall(Lang.T("L'installation de ffmpeg n'a pas abouti.", "The ffmpeg installation did not complete."));
            }
        }

        void ShowManualInstall(string reason)
        {
            MessageBox.Show(this,
                reason + "\r\n\r\n" + Lang.T(
                    "Pour l'installer à la main, au choix :\r\n"
                    + "- ouvrir un terminal et lancer « winget install Gyan.FFmpeg » ;\r\n"
                    + "- télécharger ffmpeg sur https://www.gyan.dev/ffmpeg/builds/ et poser ffmpeg.exe et ffprobe.exe à côté de Hevc2Gif.exe.",
                    "To install it by hand, either:\r\n"
                    + "- open a terminal and run \"winget install Gyan.FFmpeg\";\r\n"
                    + "- download ffmpeg from https://www.gyan.dev/ffmpeg/builds/ and put ffmpeg.exe and ffprobe.exe next to Hevc2Gif.exe."),
                FfmpegMissingTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        // ---------------------------------------------------------------- conversion

        void Start()
        {
            if (busy || installing || jobs.Count == 0) return;
            if (!CheckFfmpeg(true)) return;

            var options = new RunOptions();
            options.Width = ParseWidth();
            if (options.Width < 0)
            {
                MessageBox.Show(this, Lang.T("Largeur invalide : saisis un nombre de pixels (par exemple 800) ou « Originale ».",
                    "Invalid width: enter a number of pixels (for example 800) or \"Original\"."), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                widthBox.Focus();
                return;
            }
            options.Format = formatBox.SelectedIndex;
            options.Fps = fpsBox.SelectedIndex == 0 ? 0 : double.Parse((string)fpsBox.SelectedItem, Inv);
            options.Quality = qualityBox.SelectedIndex;
            options.Preset = (Preset)qualityBox.SelectedItem;
            options.OutputDir = outputDir;
            options.Overwrite = overwriteBox.Checked;
            options.Sources = new HashSet<string>(known, StringComparer.OrdinalIgnoreCase);
            options.Ffmpeg = FindTool("ffmpeg");
            options.Ffprobe = FindTool("ffprobe");
            options.Lossy = gifsiclePath != null && options.Format == FormatGif ? CompressionLevels[compressionBox.SelectedIndex] : 0;
            options.Gifsicle = options.Lossy > 0 ? gifsiclePath : null;
            if (options.OutputDir != null)
            {
                try { Directory.CreateDirectory(options.OutputDir); }
                catch (Exception ex)
                {
                    MessageBox.Show(this, Lang.T("Dossier de sortie inutilisable :", "The output folder cannot be used:") + "\r\n" + ex.Message,
                        Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
            }

            // Tout est déjà converti : un nouveau clic relance la liste entière (réglages modifiés entre-temps).
            var todo = new List<Job>();
            foreach (Job job in jobs) if (job.State != JobState.Done) todo.Add(job);
            if (todo.Count == 0) todo.AddRange(jobs);
            foreach (Job job in todo)
            {
                job.State = JobState.Pending;
                job.Error = null;
                job.GifSize = 0;
                job.GifPath = null;
                job.Item.SubItems[2].Text = "";
                job.Item.SubItems[3].Text = Waiting;
                job.Item.ForeColor = SystemColors.WindowText;
            }

            SaveSettings();
            busy = true;
            cancel = false;
            doneCount = 0;
            totalCount = todo.Count;
            reservedOutputs.Clear();
            progress.Maximum = totalCount;
            progress.Value = 0;
            SetControlsEnabled(false);
            goButton.Text = Lang.T("Arrêter", "Stop");
            statusLabel.Text = string.Format(Lang.Culture, Converting + " 0 / {0}", totalCount);
            watch = Stopwatch.StartNew();

            // Palette et tramage ne sont pas multi-threadés dans ffmpeg : le gain vient de plusieurs fichiers en parallèle.
            int parallel = Math.Max(1, Math.Min(8, Environment.ProcessorCount / 2));
            var parallelOptions = new ParallelOptions();
            parallelOptions.MaxDegreeOfParallelism = parallel;

            Task.Factory.StartNew(delegate()
            {
                Parallel.ForEach(todo, parallelOptions, delegate(Job job)
                {
                    if (cancel) return;
                    job.State = JobState.Running;
                    Post(delegate { job.Item.SubItems[3].Text = Converting; });
                    try
                    {
                        Convert(job, options);
                        job.State = JobState.Done;
                    }
                    catch (Exception ex)
                    {
                        job.State = cancel ? JobState.Pending : JobState.Failed;
                        job.Error = ex.Message;
                    }
                    Post(delegate { JobFinished(job); });
                });
            }, TaskCreationOptions.LongRunning).ContinueWith(delegate(Task t) { Post(Finished); });
        }

        void Post(MethodInvoker action)
        {
            try { if (!IsDisposed && IsHandleCreated) BeginInvoke(action); } catch (Exception) { }
        }

        void Stop()
        {
            cancel = true;
            goButton.Enabled = false;
            statusLabel.Text = Lang.T("Arrêt…", "Stopping…");
            lock (sync)
            {
                foreach (Process process in running)
                {
                    try { if (!process.HasExited) process.Kill(); } catch (Exception) { }
                }
            }
        }

        void JobFinished(Job job)
        {
            if (job.State == JobState.Done)
            {
                job.Item.SubItems[2].Text = FormatSize(job.GifSize);
                job.Item.SubItems[3].Text = Lang.T("Terminé", "Done");
                job.Item.ToolTipText = job.GifPath;
            }
            else if (job.State == JobState.Failed)
            {
                job.Item.SubItems[3].Text = Lang.T("Erreur : ", "Error: ") + ShortError(job);
                job.Item.ForeColor = Color.FromArgb(176, 0, 32);
                job.Item.ToolTipText = job.Error;
            }
            else
            {
                job.Item.SubItems[3].Text = Stopped;
            }
            doneCount++;
            progress.Value = Math.Min(doneCount, progress.Maximum);
            if (!cancel) statusLabel.Text = string.Format(Lang.Culture, Converting + " {0} / {1}", doneCount, totalCount);
        }

        void Finished()
        {
            watch.Stop();
            busy = false;
            SetControlsEnabled(true);
            goButton.Text = Lang.T("Lancer", "Start");
            goButton.Enabled = true;

            int ok = 0, failed = 0;
            long source = 0, gif = 0;
            foreach (Job job in jobs)
            {
                if (job.State == JobState.Done) { ok++; source += job.SourceSize; gif += job.GifSize; }
                else if (job.State == JobState.Failed) failed++;
                else job.Item.SubItems[3].Text = Waiting;
            }
            var text = new StringBuilder();
            if (cancel) text.Append(Stopped + " · ");
            text.AppendFormat(Lang.Culture, Lang.T("{0} fichier{1} créé{1} en {2:N1} s", "{0} file{1} created in {2:N1} s"), ok, Lang.S(ok), watch.Elapsed.TotalSeconds);
            if (ok > 0) text.AppendFormat(Lang.Culture, " · {0} → {1}", FormatSize(source), FormatSize(gif));
            if (failed > 0)
                text.AppendFormat(Lang.Culture, Lang.T(" · {0} erreur{1} (double-clic pour le détail)", " · {0} error{1} (double-click for details)"), failed, Lang.S(failed));
            statusLabel.Text = text.ToString();
            clearButton.Enabled = jobs.Count > 0;

            if (shotPath != null) DelayedShot();
            else if (autoStart) Close();
        }

        void SetControlsEnabled(bool enabled)
        {
            foreach (Control c in new Control[] { widthBox, fpsBox, qualityBox, overwriteBox, outputButton, addButton, clearButton })
                c.Enabled = enabled;
            formatBox.Enabled = enabled;
            UpdateCompressionAvailability();
            outputResetButton.Enabled = enabled && outputDir != null;
        }

        // La compression gifsicle ne concerne que le GIF : la liste est grisée pour les autres formats.
        void UpdateCompressionAvailability()
        {
            compressionBox.Enabled = !busy && gifsiclePath != null && formatBox.SelectedIndex == FormatGif;
        }

        // Résumé d'une erreur ffmpeg pour la colonne État ; le message complet reste en infobulle et au double-clic.
        static string ShortError(Job job)
        {
            string text = job.Error ?? "";
            if (text.IndexOf("Invalid data found", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("moov atom not found", StringComparison.OrdinalIgnoreCase) >= 0)
                return Lang.T("vidéo illisible ou corrompue", "unreadable or corrupted video");
            if (text.IndexOf("No such file", StringComparison.OrdinalIgnoreCase) >= 0) return Lang.T("fichier introuvable", "file not found");
            if (text.IndexOf("Permission denied", StringComparison.OrdinalIgnoreCase) >= 0)
                return Lang.T("accès refusé (fichier ou dossier protégé)", "access denied (protected file or folder)");
            if (text.IndexOf("No space left", StringComparison.OrdinalIgnoreCase) >= 0) return Lang.T("disque plein", "disk full");
            string unknown = Lang.T("inconnue", "unknown");
            string[] lines = text.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length == 0) return unknown;
            string last = lines[lines.Length - 1].Replace(job.Path + ": ", "").Replace(job.Path, "").Trim();
            return last.Length > 0 ? last : unknown;
        }

        // Exécuté sur un thread de travail : ne touche à aucun contrôle.
        void Convert(Job job, RunOptions options)
        {
            if (!File.Exists(job.Path)) throw new Exception(Lang.T("Fichier introuvable", "File not found"));

            // 1. Cadence et type de couleurs de la source
            string probe = Run(options.Ffprobe,
                "-v error -select_streams v:0 -show_entries stream=avg_frame_rate,r_frame_rate,color_transfer -of default=nw=1 " + Quote(job.Path), true);
            double sourceFps = 0;
            string sourceFpsText = null, transfer = "";
            foreach (string raw in probe.Split('\n'))
            {
                string line = raw.Trim();
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line.Substring(0, eq), value = line.Substring(eq + 1);
                if (key == "color_transfer") transfer = value;
                else if (key == "avg_frame_rate" || (key == "r_frame_rate" && sourceFps <= 0))
                {
                    double parsed = ParseRational(value);
                    if (parsed > 0) { sourceFps = parsed; sourceFpsText = value; }
                }
            }
            if (probe.IndexOf("frame_rate", StringComparison.Ordinal) < 0) throw new Exception(Lang.T("Aucune piste vidéo lisible", "No readable video track"));

            // 2. Chaîne de filtres commune à tous les formats
            var chain = new List<string>();
            if (transfer == "smpte2084" || transfer == "arib-std-b67") chain.Add(HdrToSdr);
            // Cadence demandée (0 = d'origine), plafonnée pour le GIF, et jamais plus d'images que la source n'en contient.
            double wanted = options.Fps > 0 ? options.Fps : double.MaxValue;
            if (options.Format == FormatGif) wanted = Math.Min(wanted, GifMaxFps);
            if (sourceFps > 0 && sourceFps < wanted - 0.01) chain.Add("fps=" + sourceFpsText);
            else if (wanted < double.MaxValue) chain.Add("fps=" + wanted.ToString("0.###", Inv));
            // Jamais d'agrandissement : min(largeur demandée, largeur source).
            if (options.Width > 0) chain.Add("scale=w='min(" + options.Width.ToString(Inv) + ",iw)':h=-1:flags=lanczos");
            // VP9 en 4:2:0 exige des dimensions paires : on rogne au plus un pixel.
            if (options.Format == FormatWebm) chain.Add("crop=trunc(iw/2)*2:trunc(ih/2)*2");
            if (chain.Count == 0) chain.Add("null");
            string filters = string.Join(",", chain.ToArray());

            string target = ReserveOutput(job, options);
            string folder = System.IO.Path.GetDirectoryName(target);
            string id = Guid.NewGuid().ToString("N");
            string palette = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "hevc2gif-" + id + ".png");
            string partial = System.IO.Path.Combine(folder, "." + id + ".part");
            string compressed = System.IO.Path.Combine(folder, "." + id + ".part2");

            try
            {
                if (options.Format == FormatWebp)
                {
                    // WebP animé : une seule passe, couleurs complètes, directement depuis la vidéo source.
                    Run(options.Ffmpeg, "-v error -nostdin -y -i " + Quote(job.Path) + " -an -sn -vf \"" + filters + "\" -c:v libwebp_anim -lossless 0 -q:v "
                        + WebpQuality[options.Quality].ToString(Inv) + " -compression_level 4 -loop 0 -pix_fmt yuv420p -f webp " + Quote(partial), false);
                }
                else if (options.Format == FormatWebm)
                {
                    // WebM VP9 : une seule passe à qualité constante, directement depuis la vidéo source, sans le son.
                    Run(options.Ffmpeg, "-v error -nostdin -y -i " + Quote(job.Path) + " -an -sn -vf \"" + filters + "\" -c:v libvpx-vp9 -crf "
                        + WebmCrf[options.Quality].ToString(Inv) + " -b:v 0 -row-mt 1 -cpu-used 2 -pix_fmt yuv420p -f webm " + Quote(partial), false);
                }
                else
                {
                // 3. Passe 1 : palette de 256 couleurs calculée sur toute la vidéo
                Run(options.Ffmpeg, "-v error -nostdin -y -i " + Quote(job.Path) + " -an -sn -vf \"" + filters + ",palettegen=" + options.Preset.PaletteGen
                    + "\" -frames:v 1 -update 1 " + Quote(palette), false);
                if (cancel) throw new Exception(Stopped);

                // 4. Passe 2 : encodage du GIF avec cette palette, dans un fichier provisoire
                Run(options.Ffmpeg, "-v error -nostdin -y -i " + Quote(job.Path) + " -i " + Quote(palette) + " -an -sn -filter_complex \"[0:v]" + filters
                    + "[x];[x][1:v]paletteuse=" + options.Preset.PaletteUse + "\" -loop 0 -f gif " + Quote(partial), false);
                }
                if (cancel) throw new Exception(Stopped);

                long size = new FileInfo(partial).Length;
                if (size == 0) throw new Exception(Lang.T("Fichier de sortie vide", "Empty output file"));

                // 5. Compression gifsicle, par l'entrée et la sortie standard : aucun chemin à lui passer, donc aucun
                //    souci d'accents. Si elle échoue ou n'allège rien, on garde le GIF de ffmpeg.
                if (options.Gifsicle != null)
                {
                    Post(delegate { if (job.State == JobState.Running) job.Item.SubItems[3].Text = Lang.T("Compression…", "Compressing…"); });
                    try
                    {
                        Run(options.Gifsicle, "-O2 --lossy=" + options.Lossy.ToString(Inv), false, partial, compressed);
                        long compressedSize = new FileInfo(compressed).Length;
                        if (compressedSize > 0 && compressedSize < size)
                        {
                            File.Delete(partial);
                            File.Move(compressed, partial);
                            size = compressedSize;
                        }
                    }
                    catch (Exception)
                    {
                        if (cancel) throw;
                    }
                }

                // 6. Le fichier existant n'est remplacé qu'une fois le nouveau entièrement écrit
                if (File.Exists(target)) File.Delete(target);
                File.Move(partial, target);
                job.GifPath = target;
                job.GifSize = size;
            }
            finally
            {
                TryDelete(palette);
                TryDelete(partial);
                TryDelete(compressed);
            }
        }

        // Choisit le fichier de sortie ; deux vidéos du même nom envoyées dans un même dossier ne s'écrasent pas.
        string ReserveOutput(Job job, RunOptions options)
        {
            string folder = options.OutputDir ?? System.IO.Path.GetDirectoryName(job.Path);
            string name = System.IO.Path.GetFileNameWithoutExtension(job.Path);
            lock (sync)
            {
                for (int n = 1; ; n++)
                {
                    string extension = FormatExtensions[options.Format];
                    string candidate = System.IO.Path.Combine(folder, n == 1 ? name + extension : name + " (" + n.ToString(Inv) + ")" + extension);
                    if (reservedOutputs.Contains(candidate)) continue;
                    // Une vidéo .webm convertie en WebM viserait son propre fichier : on prend alors le nom suivant.
                    if (options.Sources.Contains(candidate)) continue;
                    if (!options.Overwrite && File.Exists(candidate)) continue;
                    reservedOutputs.Add(candidate);
                    return candidate;
                }
            }
        }

        static double ParseRational(string text)
        {
            string[] parts = text.Trim().Split('/');
            double numerator, denominator = 1;
            if (!double.TryParse(parts[0], NumberStyles.Float, Inv, out numerator)) return 0;
            if (parts.Length > 1 && !double.TryParse(parts[1], NumberStyles.Float, Inv, out denominator)) return 0;
            return denominator > 0 ? numerator / denominator : 0;
        }

        static string Quote(string path)
        {
            return "\"" + path + "\"";
        }

        static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch (Exception) { }
        }

        // Lance un outil sans fenêtre ; renvoie sa sortie standard si demandé, lève une exception avec le message d'erreur sinon.
        // stdinFile / stdoutFile : fichiers branchés tels quels (binaire) sur l'entrée et la sortie standard de l'outil.
        string Run(string exe, string arguments, bool captureOutput, string stdinFile = null, string stdoutFile = null)
        {
            var info = new ProcessStartInfo(exe, arguments);
            info.UseShellExecute = false;
            info.CreateNoWindow = true;
            info.RedirectStandardError = true;
            info.StandardErrorEncoding = Encoding.UTF8;
            info.RedirectStandardOutput = captureOutput || stdoutFile != null;
            info.RedirectStandardInput = stdinFile != null;
            if (captureOutput) info.StandardOutputEncoding = Encoding.UTF8;

            using (var process = new Process())
            {
                process.StartInfo = info;
                var errors = new StringBuilder();
                process.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e)
                {
                    if (e.Data != null) lock (errors) errors.AppendLine(e.Data);
                };
                lock (sync)
                {
                    if (cancel) throw new Exception(Stopped);
                    process.Start();
                    running.Add(process);
                }
                try
                {
                    try { process.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (Exception) { }
                    process.BeginErrorReadLine();
                    Task feeder = null;
                    if (stdinFile != null)
                    {
                        // Écriture dans un thread à part : l'outil peut commencer à répondre avant d'avoir tout lu.
                        feeder = Task.Factory.StartNew(delegate()
                        {
                            try
                            {
                                using (FileStream source = File.OpenRead(stdinFile))
                                    source.CopyTo(process.StandardInput.BaseStream);
                            }
                            catch (Exception) { }
                            finally
                            {
                                try { process.StandardInput.Close(); } catch (Exception) { }
                            }
                        });
                    }
                    string output = "";
                    if (stdoutFile != null)
                    {
                        using (FileStream destination = File.Create(stdoutFile))
                            process.StandardOutput.BaseStream.CopyTo(destination);
                    }
                    else if (captureOutput) output = process.StandardOutput.ReadToEnd();
                    process.WaitForExit();
                    if (feeder != null) feeder.Wait();
                    if (cancel) throw new Exception(Stopped);
                    if (process.ExitCode != 0)
                    {
                        string message;
                        lock (errors) message = errors.ToString().Trim();
                        throw new Exception(message.Length > 0 ? message : System.IO.Path.GetFileNameWithoutExtension(exe) + Lang.T(" a échoué (code ", " failed (code ") + process.ExitCode.ToString(Inv) + ")");
                    }
                    return output;
                }
                finally
                {
                    lock (sync) running.Remove(process);
                }
            }
        }

        // ---------------------------------------------------------------- capture de contrôle (option --shot)

        void DelayedShot()
        {
            var timer = new System.Windows.Forms.Timer();
            timer.Interval = 600;
            timer.Tick += delegate
            {
                timer.Stop();
                try
                {
                    using (var bitmap = new Bitmap(Width, Height))
                    {
                        DrawToBitmap(bitmap, new Rectangle(0, 0, Width, Height));
                        bitmap.Save(shotPath, System.Drawing.Imaging.ImageFormat.Png);
                    }
                }
                catch (Exception) { }
                Close();
            };
            timer.Start();
        }
    }
}
