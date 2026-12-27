// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

// <summary>
//     Package format/conversion.
// </summary>
// <history>
//     2008 created by Truong Do (ductdo).
//     2009-... modified by Truong Do (TruongDo).
//     2023- Included in PowerToys.
// </history>
namespace MouseWithoutBorders.Core;

internal enum ClipboardPostAction : uint
{
    Other = 0,
    Desktop = 1,
    Mspaint = 2,
    DurableFiles = 4, // Independently resumable, checksummed file jobs.
    QueuedFiles = 3, // Portable RC4: versioned file batch with receiver acknowledgement.
    ClipboardStream = 5, // Negotiated text and image pushes on a separate connection.
}
