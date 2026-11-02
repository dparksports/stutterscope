namespace StutterScope.Core

[<AutoOpen>]
module RingHelpers =
    let nextPow2 (n: int) =
        let mutable p = 1
        while p < n do p <- p * 2
        p

/// Fixed-capacity ring buffer, lock-guarded (all published lanes are <= 10 Hz,
/// so lock cost is irrelevant; correctness beats cleverness for a diagnostic tool).
type Ring<'T>(capacity: int) =
    let cap = nextPow2 capacity
    let mask = int64 (cap - 1)
    let buf = Array.zeroCreate<'T> cap
    let gate = obj ()
    let mutable head = 0L // total items ever pushed

    member _.Capacity = cap

    member _.Push(item: 'T) =
        lock gate (fun () ->
            buf.[int (head &&& mask)] <- item
            head <- head + 1L)

    member _.Count =
        lock gate (fun () -> min head (int64 cap))

    /// Most recent items, up to max (older evicted). Returned oldest-first.
    member _.SnapshotRecent(max: int) : 'T[] =
        lock gate (fun () ->
            let available = int (min head (int64 cap))
            let n = min max available
            let first = head - int64 n
            Array.init n (fun i -> buf.[int ((first + int64 i) &&& mask)]))

    /// Full contents (oldest-first).
    member this.Snapshot() : 'T[] = this.SnapshotRecent cap
