// Licensed under the MIT license.
using System;
using System.Linq;
using System.Net.Sockets;

namespace MouseWithoutBorders.Core;

internal sealed partial class SetupController
{
    // The only two existing groups that fit are 2 + 2. The contacted group
    // owns the result. Keep its slots and row setting, then fill just the
    // open slots in the other group's existing order. Neither group's old
    // member credential is sent to the other group.
    private static SetupBook Merge(SetupBook target, SetupHello peer, DeskPeer[] roster, TcpClient socket)
    {
        if (target.Desk.People.Length != 2 || roster is not { Length: 2 } ||
            !(target.Desk with { People = roster }).Valid(peer.Device, peer.Name)) return null;
        var slots = target.Desk.Slots();
        var free = Enumerable.Range(0, slots.Length).Where(i => slots[i] == "").ToArray();
        var people = target.Desk.People.Select(p => p.Device == target.Device ? p with { Address = Local(socket) } : p)
            .Concat(roster.OrderBy(p => p.Slot).Select((p, i) => p with
            {
                Slot = free[i],
                Address = p.Device == peer.Device ? Remote(socket).ToString() : p.Address,
            })).ToArray();
        var desk = new SetupDesk(target.Desk.Id, Guid.NewGuid(), people, target.Desk.TwoRows, SetupDesk.NewSecret());
        return desk.Valid(target.Device, target.Name) ? target.Commit(new(desk, target.Key, target.Device)) : null;
    }

    // Each participant independently checks both of its original members.
    // Only the coordinator on the target side can keep its own group ID.
    // The incoming group must adopt the outside coordinator's group ID.
    private static bool ValidMerge(SetupBook before, DeskProposal plan, Guid sender)
    {
        if (before.Pending != null || before.Desk.People.Length != 2 || plan?.Desk?.People is not { Length: 4 } ||
            !plan.Desk.Valid(before.Device, before.Name) || plan.Key != before.Key || plan.Desk.Secret == before.Desk.Secret ||
            plan.Desk.DepartureBase != Guid.Empty || plan.Desk.ById(plan.Author) == null) return false;
        bool target = before.Desk.Id == plan.Desk.Id;
        if (target ? plan.Author != sender : before.Desk.ById(plan.Author) != null) return false;
        return before.Desk.People.All(p => plan.Desk.ById(p.Device) is { } kept &&
            SetupDesk.Names.Equals(p.Name, kept.Name) && (!target || p.Slot == kept.Slot));
    }
}
