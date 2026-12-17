// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;
using System.Runtime.CompilerServices;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

// In X64, we are WOW
[module: SuppressMessage("Microsoft.Portability", "CA1900:ValueTypeFieldsShouldBePortable", Scope = "type", Target = "MouseWithoutBorders.Core.DATA", Justification = "Dotnet port with style preservation")]

// <summary>
//     Package format/conversion.
// </summary>
// <history>
//     2008 created by Truong Do (ductdo).
//     2009-... modified by Truong Do (TruongDo).
//     2023- Included in PowerToys.
// </history>
namespace MouseWithoutBorders.Core;

// The beauty of "union" in C#
[StructLayout(LayoutKind.Explicit)]
internal sealed class DATA
{
    [FieldOffset(0)]
    internal PackageType Type; // 4 (first byte = package type, 1 = checksum, 2+3 = magic no.)

    [FieldOffset(sizeof(PackageType))]
    internal int Id; // 4

    [FieldOffset(sizeof(PackageType) + sizeof(uint))]
    internal ID Src; // 4

    [FieldOffset(sizeof(PackageType) + (2 * sizeof(uint)))]
    internal ID Des; // 4

    [FieldOffset(sizeof(PackageType) + (3 * sizeof(uint)))]
    internal long DateTime;

    [FieldOffset(sizeof(PackageType) + (3 * sizeof(uint)) + sizeof(long))]
    internal KEYBDDATA Kd;

    [FieldOffset(sizeof(PackageType) + (3 * sizeof(uint)))]
    internal MOUSEDATA Md;

    [FieldOffset(sizeof(PackageType) + (3 * sizeof(uint)))]
    internal ID Machine1;

    [FieldOffset(sizeof(PackageType) + (4 * sizeof(uint)))]
    internal ID Machine2;

    [FieldOffset(sizeof(PackageType) + (5 * sizeof(uint)))]
    internal ID Machine3;

    [FieldOffset(sizeof(PackageType) + (6 * sizeof(uint)))]
    internal ID Machine4;

    [FieldOffset(sizeof(PackageType) + (3 * sizeof(uint)))]
    internal ClipboardPostAction PostAction;

    [FieldOffset(sizeof(PackageType) + (7 * sizeof(uint)))]
    private long machineNameP1;

    [FieldOffset(sizeof(PackageType) + (7 * sizeof(uint)) + sizeof(long))]
    private long machineNameP2;

    [FieldOffset(sizeof(PackageType) + (7 * sizeof(uint)) + (2 * sizeof(long)))]
    private long machineNameP3;

    [FieldOffset(sizeof(PackageType) + (7 * sizeof(uint)) + (3 * sizeof(long)))]
    private long machineNameP4;

    internal string MachineName
    {
        get
        {
            string name = Common.GetString(BitConverter.GetBytes(machineNameP1))
                + Common.GetString(BitConverter.GetBytes(machineNameP2))
                + Common.GetString(BitConverter.GetBytes(machineNameP3))
                + Common.GetString(BitConverter.GetBytes(machineNameP4));
            return name.Trim();
        }

        set
        {
            byte[] machineName = Common.GetBytes(value.PadRight(32, ' '));
            machineNameP1 = BitConverter.ToInt64(machineName, 0);
            machineNameP2 = BitConverter.ToInt64(machineName, 8);
            machineNameP3 = BitConverter.ToInt64(machineName, 16);
            machineNameP4 = BitConverter.ToInt64(machineName, 24);
        }
    }

    // No references in the wire layout. Hooks reuse their mutable packet.
    internal DATA Snapshot() => (DATA)MemberwiseClone();

    public DATA()
    {
    }

    public DATA(byte[] initialData)
    {
        Bytes = initialData;
    }

    // This explicit-layout class contains only blittable fields. Keep the
    // span inside instance methods, rooted at the first field, and never pin
    // or marshal the whole object on the mouse path.
    private Span<byte> Wire => MemoryMarshal.CreateSpan(ref Unsafe.As<PackageType, byte>(ref Type), Package.PACKAGE_SIZE_EX);
    internal int WireSize => IsBigPackage ? Package.PACKAGE_SIZE_EX : Package.PACKAGE_SIZE;
    internal void CopyTo(Span<byte> destination) => Wire[..WireSize].CopyTo(destination);

    internal byte[] Bytes
    {
        get => Wire[..WireSize].ToArray();
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (value.Length > Package.PACKAGE_SIZE_EX) throw new ArgumentException("Invalid frame size.");
            var bytes = Wire;
            value.AsSpan().CopyTo(bytes);
            bytes[value.Length..].Clear();
        }
    }

    internal bool IsBigPackage
    {
        get => Type == 0
                ? throw new InvalidOperationException("Package type not set.")
                : Type switch
                {
                    PackageType.Hello or PackageType.Awake or PackageType.Heartbeat or PackageType.Heartbeat_ex or PackageType.Handshake or PackageType.HandshakeAck or PackageType.ClipboardPush or PackageType.Clipboard or PackageType.ClipboardAsk or PackageType.ClipboardImage or PackageType.ClipboardText or PackageType.ClipboardDataEnd => true,
                    _ => (Type & PackageType.Matrix) == PackageType.Matrix,
                };
    }
}
