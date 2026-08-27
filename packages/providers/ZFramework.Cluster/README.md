# ZFramework.Cluster

Transport-neutral near cache with `INVALIDATE`, `UPDATE`, and `NONE` strategies; bounded
capacity, TTL, max-idle, opt-in negative caching, monotonic versions, Pub/Sub-style change
delivery, replay-or-clear reconnect, epochs, statistics, and local invalidation callbacks.
Also provides PREPARE/READY/COMMIT/ABORT generation coordination with fencing CAS.
