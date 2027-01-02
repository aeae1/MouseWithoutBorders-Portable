// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System.Drawing;
using System.Threading;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.Class
{
    // The helper handles local landings and the hook handles remote ones.
    // Publish both axes with their destination, then claim that exact switch
    // once. A delayed consumer must never take a newer switch, even to the same PC.
    internal sealed class MouseLocation
    {
        internal sealed class Request(ID destination, Point? position)
        {
            internal ID Destination { get; } = destination;

            internal Point? Position { get; } = position;
        }

        private Request current = new(ID.NONE, null);

        internal Request Current => Volatile.Read(ref current);

        internal void Publish(ID destination, Point? position = null) =>
            Volatile.Write(ref current, new Request(destination, position));

        internal void Select(ID destination)
        {
            // A peer refresh can reaffirm a switch before the next mouse event.
            var observed = Current;
            while (observed.Destination != destination)
            {
                var replaced = Interlocked.CompareExchange(ref current, new Request(destination, null), observed);
                if (ReferenceEquals(replaced, observed)) return;
                observed = replaced;
            }
        }

        internal bool TryTake(Request request, ID destination, out Point position)
        {
            if (request.Destination == destination && request.Position is Point point &&
                ReferenceEquals(Interlocked.CompareExchange(ref current, new Request(request.Destination, null), request), request))
            {
                position = point;
                return true;
            }

            position = default;
            return false;
        }
    }
}
