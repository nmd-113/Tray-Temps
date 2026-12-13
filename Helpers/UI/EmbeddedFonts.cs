using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Text;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TrayTemps
{
    internal static class EmbeddedFonts
    {
        private const string RegularResourceName = "TrayTemps.Resources.JetBrainsMono-Regular.ttf";
        private const string ExtraBoldResourceName = "TrayTemps.Resources.JetBrainsMono-ExtraBold.ttf";
        private const string RegularFamilyName = "TrayTemps Mono";
        private const string ExtraBoldFamilyName = "TrayTemps Mono ExtraBold";
        private const string ExtraBoldFontTag = "TrayTemps.Font.ExtraBold";

        private static readonly object SyncRoot = new object();
        private static readonly PrivateFontCollection RegularFontCollection = new PrivateFontCollection();
        private static readonly PrivateFontCollection ExtraBoldFontCollection = new PrivateFontCollection();
        private static readonly List<IntPtr> FontMemory = new List<IntPtr>();
        private static readonly List<IntPtr> FontResourceHandles = new List<IntPtr>();
        private static volatile bool _initialized;

        public static FontFamily Regular { get; private set; }
        public static FontFamily ExtraBold { get; private set; }

        [DllImport("gdi32.dll")]
        private static extern IntPtr AddFontMemResourceEx(
            IntPtr pbFont,
            uint cbFont,
            IntPtr pdv,
            ref uint pcFonts);

        [DllImport("gdi32.dll")]
        private static extern bool RemoveFontMemResourceEx(IntPtr handle);

        public static void Initialize()
        {
            if (IsDesignTime())
                return;

            if (_initialized)
                return;

            lock (SyncRoot)
            {
                if (_initialized)
                    return;

                Regular = LoadFontFamilyOrFallback(RegularFontCollection, RegularResourceName, RegularFamilyName);
                ExtraBold = LoadFontFamilyOrFallback(ExtraBoldFontCollection, ExtraBoldResourceName, ExtraBoldFamilyName);

                AppDomain.CurrentDomain.ProcessExit += (s, e) => ReleaseFontMemory();
                AppDomain.CurrentDomain.DomainUnload += (s, e) => ReleaseFontMemory();

                _initialized = true;
            }
        }

        public static void ApplyTo(Control root)
        {
            if (root == null || IsDesignTime(root))
                return;

            Initialize();
            ApplyFont(root);

            // NumericUpDown owns native editor/spinner child controls. Applying the
            // embedded font to those children bypasses the parent control's DPI-aware
            // preferred-height calculation and can clip them at non-default scaling.
            if (root is NumericUpDown)
                return;

            foreach (Control child in root.Controls)
                ApplyTo(child);

            if (root.ContextMenuStrip != null)
                ApplyTo(root.ContextMenuStrip);
        }

        public static void ApplyTo(ToolStrip toolStrip)
        {
            if (toolStrip == null || IsDesignTime(toolStrip))
                return;

            Initialize();
            ApplyFont(toolStrip);

            foreach (ToolStripItem item in toolStrip.Items)
                ApplyTo(item);
        }

        private static void ApplyTo(ToolStripItem item)
        {
            if (item == null)
                return;

            Font source = item.Font;
            if (!ReferenceEquals(source, item.Owner?.Font))
            {
                Font replacement = CreateUiFont(source);
                item.Disposed += (sender, args) => replacement.Dispose();
                item.Font = replacement;
            }

            if (item is ToolStripDropDownItem dropDownItem)
            {
                foreach (ToolStripItem child in dropDownItem.DropDownItems)
                    ApplyTo(child);
            }
        }

        internal static bool IsDesignTime(IComponent component = null)
        {
            return LicenseManager.UsageMode == LicenseUsageMode.Designtime ||
                   component?.Site?.DesignMode == true;
        }

        private static void ApplyFont(Control control)
        {
            if (IsSystemSpecialCase(control)) return;

            Font source = control.Font;
            bool forceExtraBold = string.Equals(
                control.Tag as string,
                ExtraBoldFontTag,
                StringComparison.Ordinal);
            if (!forceExtraBold && ReferenceEquals(source, control.Parent?.Font)) return;

            Font replacement = CreateUiFont(source, forceExtraBold);
            control.Disposed += (sender, args) => replacement.Dispose();
            control.Font = replacement;
        }

        internal static Font CreateUiFont(Font source, bool forceExtraBold = false)
        {
            Initialize();
            source = source ?? SystemFonts.DefaultFont;
            bool useExtraBold = forceExtraBold ||
                source.Bold ||
                string.Equals(source.Name, ExtraBoldFamilyName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(source.Name, "JetBrains Mono ExtraBold", StringComparison.OrdinalIgnoreCase);
            FontFamily family = useExtraBold ? ExtraBold : Regular;
            FontStyle style = source.Style & ~FontStyle.Bold;
            if (!family.IsStyleAvailable(style))
                style = FontStyle.Regular;

            return new Font(
                family,
                source.Size,
                style,
                source.Unit,
                source.GdiCharSet,
                source.GdiVerticalFont);
        }

        private static FontFamily LoadFontFamilyOrFallback(
            PrivateFontCollection fontCollection, string resourceName, string expectedFamilyName)
        {
            try
            {
                return LoadFontFamily(fontCollection, resourceName, expectedFamilyName);
            }
            catch (Exception ex) when (ex is IOException || ex is ArgumentException ||
                ex is InvalidOperationException || ex is ExternalException)
            {
                Debug.WriteLine("Using fallback font for " + resourceName + ": " + ex.Message);
                return FontFamily.GenericMonospace;
            }
        }

        private static bool IsSystemSpecialCase(Control control)
        {
            if (string.Equals(control.Tag as string, "TrayTemps.Font.System", StringComparison.Ordinal))
                return true;
            // NumericUpDown calculates the height of its native editor/spinner from
            // the assigned font. Keep its Designer system font so Windows can choose
            // the correct preferred height for the current monitor DPI.
            if (control is NumericUpDown)
                return true;

            string controlName = control.Name ?? string.Empty;

            if (control is Label &&
                controlName.EndsWith("IconLabel", StringComparison.OrdinalIgnoreCase))
                return true;

            return false;
        }

        private static FontFamily LoadFontFamily(
            PrivateFontCollection fontCollection,
            string resourceName,
            string expectedFamilyName)
        {
            Assembly assembly = Assembly.GetExecutingAssembly();

            using (Stream stream = assembly.GetManifestResourceStream(resourceName))
            {
                if (stream == null)
                    throw new InvalidOperationException("Font resource not found: " + resourceName);

                byte[] fontData = new byte[stream.Length];
                int offset = 0;
                while (offset < fontData.Length)
                {
                    int read = stream.Read(fontData, offset, fontData.Length - offset);
                    if (read == 0)
                        throw new EndOfStreamException("Incomplete font resource: " + resourceName);
                    offset += read;
                }

                IntPtr fontPointer = Marshal.AllocCoTaskMem(fontData.Length);
                try
                {
                    Marshal.Copy(fontData, 0, fontPointer, fontData.Length);
                    fontCollection.AddMemoryFont(fontPointer, fontData.Length);
                }
                catch
                {
                    Marshal.FreeCoTaskMem(fontPointer);
                    throw;
                }
                FontMemory.Add(fontPointer);

                uint fontCount = 0;
                IntPtr fontResourceHandle = AddFontMemResourceEx(
                    fontPointer,
                    (uint)fontData.Length,
                    IntPtr.Zero,
                    ref fontCount);

                if (fontResourceHandle != IntPtr.Zero)
                    FontResourceHandles.Add(fontResourceHandle);

                FontFamily selectedFamily = null;
                FontFamily[] families = fontCollection.Families;
                foreach (FontFamily family in families)
                {
                    if (selectedFamily == null &&
                        string.Equals(family.Name, expectedFamilyName, StringComparison.OrdinalIgnoreCase))
                    {
                        selectedFamily = family;
                    }
                    else
                    {
                        family.Dispose();
                    }
                }

                if (selectedFamily == null)
                    throw new InvalidOperationException(
                        "Font family not found in resource " + resourceName + ": " + expectedFamilyName);

                return selectedFamily;
            }
        }

        private static void ReleaseFontMemory()
        {
            lock (SyncRoot)
            {
                if (!_initialized)
                    return;
                _initialized = false;
                Regular?.Dispose();
                ExtraBold?.Dispose();
                RegularFontCollection.Dispose();
                ExtraBoldFontCollection.Dispose();

                foreach (IntPtr handle in FontResourceHandles)
                {
                    if (handle != IntPtr.Zero)
                        RemoveFontMemResourceEx(handle);
                }

                FontResourceHandles.Clear();

                foreach (IntPtr pointer in FontMemory)
                {
                    if (pointer != IntPtr.Zero)
                        Marshal.FreeCoTaskMem(pointer);
                }

                FontMemory.Clear();
            }
        }
    }
}
