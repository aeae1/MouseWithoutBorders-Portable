// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

namespace MouseWithoutBorders.Core;

// Upstream desktop-switch callbacks are intentionally inert in Portable.
internal static class Service
{
    internal static void StartMouseWithoutBordersService(string desktopToRunMouseWithoutBordersOn = null) { }
    internal static void StartServiceAndSendLogoffSignal() { }
}
