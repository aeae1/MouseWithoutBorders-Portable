// Licensed under the MIT license.
using System;

namespace MouseWithoutBorders.Core;

// UI snapshots are immutable. All deadlines use Environment.TickCount64.
internal sealed record SetupResult(string Name, Guid Token, long ExpiresAt, bool OtherGroup, bool Reconnect);
internal sealed record SetupComparison(string Name, string Digits, long ExpiresAt, bool Confirmed, string Detail);
internal sealed record SetupView(
    string Name, string Key, string[] Slots, bool TwoRows, string[] Online, long VisibleUntil,
    bool Searching, bool ShowResults, SetupResult[] Results, string[] AlreadyIncluded,
    SetupComparison Comparison, string LockedBy, string ReconnectTo, bool KeyExpired,
    bool Busy, string Notice, bool Warning, long Revision, string[] Leaving, bool HasPaired = false);
internal sealed record SetupEdit(string[] Slots, bool TwoRows, string NewKey = null,
    string JoinName = null, bool Leave = false, bool ResetKey = false);
