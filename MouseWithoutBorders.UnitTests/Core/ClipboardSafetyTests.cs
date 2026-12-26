// Licensed under the MIT license.
using System.Net.Sockets;
using System.Drawing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;
using Clipboard = MouseWithoutBorders.Core.Clipboard;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
[DoNotParallelize]
public sealed class ClipboardSafetyTests
{
    [TestMethod]
    public void IgnoreOldFileListsAndRevocationsButKeepLargeClipboardNotices()
    {
        var packet = new DATA { Type = PackageType.Clipboard };
        Assert.IsFalse(Clipboard.IsLegacyFileList(packet));
        packet.Machine1 = (ID)0x4C464C31;
        packet.Machine2 = (ID)42;
        packet.Machine3 = (ID)3;
        Assert.IsTrue(Clipboard.IsLegacyFileList(packet));
        packet.Machine3 = ID.NONE;
        Assert.IsTrue(Clipboard.IsLegacyFileList(packet));
    }

    [TestMethod]
    public void ClipboardPullOnlyAcceptsTextOrImageBytes()
    {
        foreach (string name in new[] { "text", "image" })
        {
            var header = new TransferHeader(2 * 1024 * 1024, name);
            Assert.IsTrue(Clipboard.AcceptsPayload(ClipboardPostAction.Other, header));
            Assert.IsFalse(Clipboard.AcceptsPayload(ClipboardPostAction.Desktop, header));
            var file = TransferHeader.Parse(TransferHeader.EncodeFile(12, @"C:\Files\" + name));
            Assert.IsFalse(Clipboard.AcceptsPayload(ClipboardPostAction.Other, file));
            Assert.IsTrue(Clipboard.AcceptsPayload(ClipboardPostAction.Desktop, file));
            Assert.IsFalse(Clipboard.AcceptsPayload((ClipboardPostAction)99, file));
        }
    }

    [TestMethod]
    public void OlderSingleFileClipboardStopsAtHeaderEvenWithTransfersEnabled()
    {
        bool share = Setting.Values.ShareClipboard, transfer = Setting.Values.TransferFile;
        try
        {
            Setting.Values.ShareClipboard = Setting.Values.TransferFile = true;
            using var input = new MemoryStream();
            input.Write(TransferHeader.EncodeFile(12, @"C:\Files\photo.png"));
            input.Write(new byte[12]);
            input.Position = 0;
            using var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
            Clipboard.ReceiveAndProcessClipboardData("Laptop", socket, input, ClipboardPostAction.Other);
            Assert.AreEqual((long)TransferHeader.Size, input.Position);
        }
        finally
        {
            Setting.Values.ShareClipboard = share;
            Setting.Values.TransferFile = transfer;
        }
    }

    [TestMethod]
    public void OrdinaryClipboardPullCannotSendADragSource()
    {
        bool share = Setting.Values.ShareClipboard, transfer = Setting.Values.TransferFile;
        var original = Clipboard.Published;
        string? drag = Clipboard.LastDragDropFile;
        try
        {
            Setting.Values.ShareClipboard = Setting.Values.TransferFile = true;
            Clipboard.LastDragDropFile = @"C:\Files\drag.txt";
            Clipboard.Published = new Clipboard.CopyData(new byte[] { 1, 2, 3 }, true);
            using var output = new MemoryStream();
            using var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
            SocketStuff.SendClipboardData(socket, output, "Laptop", ClipboardPostAction.Other);
            var header = TransferHeader.Parse(output.ToArray()[..TransferHeader.Size]);
            Assert.AreEqual(new TransferHeader(3, "image"), header);
            CollectionAssert.AreEqual(Clipboard.Published.Bytes, output.ToArray()[TransferHeader.Size..(TransferHeader.Size + 3)]);
        }
        finally
        {
            Clipboard.LastDragDropFile = drag;
            Clipboard.Published = original;
            Setting.Values.ShareClipboard = share;
            Setting.Values.TransferFile = transfer;
        }
    }

    [TestMethod]
    public void DropUsesReleaseWindowAndAsksIfItChangesOrHasAmbiguousTabs()
    {
        var target = new TransferDropDestination.Drop(new Point(-101, 123), (IntPtr)41, (IntPtr)32, 1, "CabinetWClass", "A");
        string? Lookup(IntPtr window) => window == (IntPtr)41 ? "A" : "B";
        string? Choose(Func<TransferDropDestination.Drop, bool> valid, Func<IntPtr, string?> lookup) =>
            TransferDropDestination.Choose(target, valid, lookup!, () => "Default", () => "Ask");
        Assert.AreEqual("A", Choose(_ => true, Lookup));
        Assert.AreEqual("Ask", Choose(_ => false, Lookup));
        int checks = 0;
        Assert.AreEqual("Ask", Choose(_ => ++checks == 1, Lookup));
        Assert.AreEqual("Ask", Choose(_ => true, _ => null));
        Assert.AreEqual("Default", TransferDropDestination.Choose(target with { ClassName = "Progman" },
            _ => true, _ => "A", () => "Default", () => "Ask"));
    }
}
