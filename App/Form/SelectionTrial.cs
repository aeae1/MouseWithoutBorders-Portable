// Copyright (c) Mouse Without Borders Portable contributors
// Licensed under the MIT license.
using System;
using System.Windows.Forms;

namespace MouseWithoutBorders;

// The tray changes one local, session-only choice. Receiving and sending
// threads read the same mode. File transfers never consult this switch.
internal static class SelectionTrial
{
    private enum Mode { Off, TextPreview, TextOnly, TextAndPictures }
    private static volatile Mode mode = Mode.TextPreview;

    internal static bool Enabled => mode != Mode.Off;
    internal static bool Pictures => mode == Mode.TextAndPictures;
    internal static bool Preview => mode is Mode.TextPreview or Mode.TextAndPictures;

    internal static ToolStripMenuItem CreateMenu(Action modeChanged)
    {
        var menu = new ToolStripMenuItem("Selection drag test")
        {
            Name = "selectionDragTest",
            ToolTipText = "Choose what this PC can send and receive by dragging. Restarting MWB restores A.",
        };
        menu.DropDown.ShowItemToolTips = true;
        Add(Mode.Off, "Off · Files only",
            "Turn off dragging selected text and pictures to or from this PC. File drags still work as usual.");
        Add(Mode.TextPreview, "A · Text with preview",
            "Send and receive selected text. A faint preview follows the pointer when dragging text onto this PC.");
        Add(Mode.TextOnly, "B · Text without preview",
            "Send and receive selected text. Hide the preview when dragging text onto this PC.");
        Add(Mode.TextAndPictures, "C · Text and pictures with preview",
            "Drag selected text and supported pictures. Both PCs need C for pictures. Show previews on this PC.");
        menu.DropDownItems.Add(new ToolStripSeparator());
        menu.DropDownItems.Add(new ToolStripLabel("Text needs A, B or C on both PCs."));
        menu.DropDownItems.Add(new ToolStripLabel("Pictures need C on both PCs."));
        menu.DropDownItems.Add(new ToolStripLabel("The receiving PC controls the preview."));
        menu.DropDownOpening += (_, _) => RefreshChecks();
        RefreshChecks();
        return menu;

        void Add(Mode value, string label, string hint)
        {
            var option = new ToolStripMenuItem(label)
            {
                Name = "selectionDrag" + value,
                Tag = value,
                ToolTipText = hint,
            };
            option.Click += (_, _) =>
            {
                if (mode == value) return;
                mode = value;
                RefreshChecks();
                modeChanged();
            };
            menu.DropDownItems.Add(option);
        }

        void RefreshChecks()
        {
            var current = mode;
            foreach (ToolStripItem item in menu.DropDownItems)
                if (item is ToolStripMenuItem choice && choice.Tag is Mode value)
                    choice.Checked = value == current;
        }
    }
}
