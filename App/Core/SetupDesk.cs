// Licensed under the MIT license.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MouseWithoutBorders.Core;

internal sealed record DeskPeer(Guid Device, string Name, int Slot, string Address = "");
internal sealed record SetupDesk(Guid Id, Guid Change, DeskPeer[] People, bool TwoRows, string Secret,
    Guid DepartureBase = default)
{
    internal static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    internal static bool ValidName(string name) => name is { Length: > 0 and <= 32 }
        && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_' || c == '.')
        && name[0] != '.' && name[^1] != '.' && !name.Contains("..")
        && !IPAddress.TryParse(name, out _);
    internal static bool ValidKey(string key) => key is { Length: >= 4 and <= 22 }
        && !key.Any(c => char.IsControl(c) || char.IsWhiteSpace(c));

    internal static string NewSecret() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    internal static Guid HashId(string input) => new(SHA256.HashData(Encoding.UTF8.GetBytes(input)).AsSpan(0, 16));
    internal DeskPeer ByName(string name) => People.FirstOrDefault(p => Names.Equals(p.Name, name));
    internal DeskPeer ById(Guid id) => People.FirstOrDefault(p => p.Device == id);
    internal string[] Slots()
    {
        string[] slots = ["", "", "", ""];
        foreach (var peer in People) slots[peer.Slot] = peer.Name;
        return slots;
    }

    internal bool Valid(Guid device, string name)
    {
        if (People is not { Length: > 0 and <= 4 } || Change == Guid.Empty ||
            (Id == Guid.Empty && People.Length != 1) || Secret is not { Length: 64 } || !Secret.All(char.IsAsciiHexDigit))
            return false;
        HashSet<Guid> ids = new();
        HashSet<string> names = new(Names);
        HashSet<int> slots = new();
        foreach (var p in People)
        {
            if (p == null || p.Device == Guid.Empty || !ids.Add(p.Device) || !ValidName(p.Name) || !names.Add(p.Name)
                || p.Slot is < 0 or > 3 || !slots.Add(p.Slot) || p.Address == null ||
                (p.Address != "" && (!IPAddress.TryParse(p.Address, out var ip) || ip.IsIPv6Multicast))) return false;
        }
        return Names.Equals(ById(device)?.Name, name);
    }

    // A local departure does not wait for an online quorum. Its recipients
    // can therefore see several departures in different orders. Keep the last
    // shared revision until the next coordinated edit or admission.
    internal Guid Generation => DepartureBase == Guid.Empty ? Change : DepartureBase;

    internal SetupDesk Without(Guid device)
    {
        var people = People.Where(p => p.Device != device).ToArray();
        var roster = string.Join("/", people.Select(p => p.Device).Order());
        return this with { People = people, DepartureBase = Generation, Change = HashId($"depart/{Generation}/{roster}") };
    }
}

internal sealed record SetupReturn(Guid Group, DeskPeer[] Contacts, int Slot, bool KeyChanged = false);
internal sealed record DeskProposal(SetupDesk Desk, string Key, Guid Author, EdgeOptions Edges = null);
internal sealed record SetupBook(Guid Device, SetupDesk Desk, SetupReturn Previous = null,
    long Chosen = 0, bool Retained = false, DeskProposal Pending = null)
{
    [JsonIgnore] internal string Key { get; init; }
    internal DeskPeer Me => Desk.ById(Device);
    internal string Name => Me.Name;
    internal bool Grouped => Desk.People.Length > 1;
    internal IEnumerable<DeskPeer> Others => Desk.People.Where(x => x.Device != Device);
    internal static SetupBook Solo(string name, string key, Guid device)
        => new SetupBook(device, new SetupDesk(Guid.Empty, Guid.NewGuid(),
            [new DeskPeer(device, name, 0)], false, SetupDesk.NewSecret())) { Key = key };

    internal static SetupBook Load(string name, string key, string[] slots, bool two, string metadata)
    {
        if (!SetupDesk.ValidName(name)) throw new InvalidDataException("The local Windows name is unsupported.");
        if (!string.IsNullOrEmpty(metadata))
        {
            var value = JsonSerializer.Deserialize<SetupBook>(metadata);
            if (value?.Desk == null || !value.Desk.Valid(value.Device, name)
                || (value.Previous != null && (value.Grouped || value.Previous.Group == Guid.Empty ||
                    value.Previous.Slot is < 0 or > 3 || value.Previous.Contacts is not { Length: > 0 and <= 3 }
                    || value.Previous.Contacts.Any(x => x == null || !SetupDesk.ValidName(x.Name)))))
                throw new InvalidDataException("These preferences belong to a different PC or contain an invalid layout.");
            if (value.Pending is { } next && (!SetupDesk.ValidKey(next.Key) || next.Desk == null ||
                !next.Desk.Valid(value.Device, name) || next.Desk.ById(next.Author) == null))
                throw new InvalidDataException("Invalid pending computer setup.");
            return value with { Key = key };
        }

        // Independently upgraded copies of the same saved layout derive the same
        // initial desk, even if their local slot order differs. No key is advertised.
        var configured = slots.Where(s => !string.IsNullOrWhiteSpace(s)).ToArray();
        if (configured.Length < 2) return Solo(name, key, Guid.NewGuid());
        if (slots.Length > 4 || configured.Any(n => !SetupDesk.ValidName(n)) ||
            configured.Distinct(SetupDesk.Names).Count() != configured.Length || !configured.Contains(name, SetupDesk.Names))
            throw new InvalidDataException("Check this computer’s name and saved layout before pairing.");
        var people = configured.Select(n => new DeskPeer(SetupDesk.HashId("member/" + n.ToUpperInvariant()),
            n, Array.IndexOf(slots, n))).ToArray();
        string roster = "MWB-B1/" + string.Join("/", configured.Select(n => n.ToUpperInvariant()).Order(StringComparer.Ordinal));
        var id = SetupDesk.HashId(roster);
        var secret = Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(roster)));
        var desk = new SetupDesk(id, id, people, two, secret);
        return new SetupBook(desk.ByName(name).Device, desk) { Key = key };
    }

    internal SetupBook Detached(bool reset, bool keyChanged = false)
    {
        var result = Solo(Name, reset ? Encryption.CreateRandomKey() : Key, Device);
        if (reset) return result;
        if (!Grouped) return this;
        return result with { Previous = new SetupReturn(Desk.Id, Others.ToArray(), Me.Slot, keyChanged), Retained = true };
    }

    internal SetupBook Commit(DeskProposal plan) => new(Device, plan.Desk) { Key = plan.Key };

    internal SetupBook Edit(SetupEdit edit)
    {
        string key = edit.NewKey ?? Key;
        if (edit.Slots is not { Length: 4 } || !SetupDesk.ValidKey(key))
            throw new InvalidDataException("Check the key and computer layout.");
        var members = edit.Slots.Select((n, i) => string.IsNullOrEmpty(n) ? null :
            (Desk.ByName(n) ?? throw new InvalidDataException("Use Find PCs to add a computer.")) with { Slot = i })
            .Where(p => p != null).ToArray();
        var next = Desk with
        {
            People = members, TwoRows = edit.TwoRows, Change = Guid.NewGuid(), DepartureBase = Guid.Empty,
            Secret = key != Key || members.Length < Desk.People.Length ? SetupDesk.NewSecret() : Desk.Secret,
        };
        if (!next.Valid(Device, Name)) throw new InvalidDataException("Each PC must appear exactly once.");
        return this with { Desk = next, Key = key, Pending = null, Retained = Retained && key == Key,
            Chosen = key != Key ? DateTime.UtcNow.Ticks : Chosen };
    }
}

// Only this non-secret introduction is exchanged before confirmation.
internal sealed record SetupHello(Guid Offer, Guid Device, string Name, Guid Group, int Count,
    long Chosen, bool Retained, Guid FormerGroup, int OldSlot, int TcpPort)
{
    internal static SetupHello For(SetupBook b, Guid offer, int port) =>
        new(offer, b.Device, b.Name, b.Desk.Id, b.Desk.People.Length, b.Chosen, b.Retained,
            b.Previous?.Group ?? Guid.Empty, b.Previous?.Slot ?? -1, port);

    internal bool Compatible(SetupHello peer, bool merging = false) =>
        peer != null && peer.Offer == Offer && peer.TcpPort == TcpPort && peer.Device != Guid.Empty
        && peer.Device != Device && SetupDesk.ValidName(peer.Name) && !SetupDesk.Names.Equals(peer.Name, Name)
        && peer.Count is >= 1 and <= 4 && peer.OldSlot is >= -1 and < 4 && Count + peer.Count <= 4
        && (merging ? Count == 2 && peer.Count == 2 && Group != peer.Group : peer.Count == 1 || Count == 1)
        && (peer.Count == 1 || peer.Group != Guid.Empty)
        && (!peer.Retained || (peer.Group == Guid.Empty && peer.Count == 1)) && peer.Chosen >= 0;

    internal static SetupHello Owner(SetupHello host, SetupHello finder)
    {
        if (host.Count > 1 || finder.Count > 1) return host.Count > 1 ? host : finder;
        if ((host.Group == Guid.Empty) != (finder.Group == Guid.Empty)) return host.Group != Guid.Empty ? host : finder;
        if (host.Retained != finder.Retained) return host.Retained ? finder : host;
        if (host.Chosen != finder.Chosen)
            return host.Chosen == 0 || (finder.Chosen > 0 && finder.Chosen < host.Chosen) ? finder : host;
        if (host.Chosen > 0) return host.Device.CompareTo(finder.Device) < 0 ? host : finder;
        return host;
    }

    internal bool FreshKey(SetupHello other) =>
        Group == Guid.Empty && (Retained || (other.Retained && Chosen == 0));

    internal DeskProposal Add(SetupBook book, SetupHello peer, string localAddress, string remoteAddress, bool manual)
    {
        if (!Compatible(peer) || peer.Count != 1 || book.Desk.ByName(peer.Name) != null || book.Desk.ById(peer.Device) != null)
            throw new InvalidDataException("That PC is already included, has a duplicate name, or belongs to another group.");
        var slots = book.Desk.Slots();
        int slot = Group != Guid.Empty && peer.FormerGroup == Group && peer.OldSlot >= 0 && slots[peer.OldSlot] == ""
            ? peer.OldSlot : Array.IndexOf(slots, "");
        var members = book.Desk.People.Select(p => p.Device == Device ? p with { Address = localAddress } : p)
            .Append(new DeskPeer(peer.Device, peer.Name, slot, remoteAddress)).ToArray();
        var desk = new SetupDesk(Group == Guid.Empty ? Guid.NewGuid() : Group, Guid.NewGuid(), members,
            book.Desk.TwoRows, SetupDesk.NewSecret());
        return new DeskProposal(desk, !manual && FreshKey(peer) ? Encryption.CreateRandomKey() : book.Key, Device);
    }
}
