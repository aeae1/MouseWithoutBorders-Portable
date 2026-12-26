// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

namespace MouseWithoutBorders;

/// <summary>
/// PineLime.ico uses flat frames through 40 px for title bars and dimensional
/// artwork from 48 px up for Explorer and About. TrayConnection draws the tray
/// separately so only a live connection can change its appearance.
/// </summary>
internal static class StandaloneBranding
{
    private const string ProductIconResourceName = "MouseWithoutBorders.PineLime.ico";

    internal static Icon CreateProductIcon()
    {
        return CreateProductIcon(new Size(32, 32));
    }

    internal static Icon CreateProductIcon(Size size)
    {
        Stream resource = Assembly.GetExecutingAssembly().GetManifestResourceStream(ProductIconResourceName);
        if (resource is not null)
        {
            using (resource)
            using (Icon embeddedIcon = new(resource, size))
            {
                return (Icon)embeddedIcon.Clone();
            }
        }

        using Icon associatedIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        return associatedIcon is null
            ? (Icon)SystemIcons.Application.Clone()
            : (Icon)associatedIcon.Clone();
    }

    internal static Bitmap CreateProductIconBitmap()
    {
        return CreateProductIconBitmap(new Size(32, 32));
    }

    internal static Bitmap CreateProductIconBitmap(Size size)
    {
        using Icon icon = CreateProductIcon(size);
        return icon.ToBitmap();
    }

    internal static void Apply(System.Windows.Forms.Form form) => form.Icon = CreateProductIcon();
}

internal partial class FrmScreen
{
    protected override void OnShown(EventArgs e)
    {
        StandaloneBranding.Apply(this);
        base.OnShown(e);
    }
}

internal partial class FrmMatrix
{
    protected override void OnShown(EventArgs e)
    {
        StandaloneBranding.Apply(this);
        base.OnShown(e);
    }
}

public partial class SettingsForm
{
    protected override void OnShown(EventArgs e)
    {
        StandaloneBranding.Apply(this);
        base.OnShown(e);
    }
}
