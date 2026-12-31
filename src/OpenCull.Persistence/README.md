# Persistence

Transactional .ocproj SQLite projects, serialized writers, an exclusive editor lease, versioned migration with a unique backup, persistent group corrections, and incremental validation journals.

No photo contents are decoded here. Validation completion updates inventory paths, groups, and selection in one idempotent transaction. The repository rejects classification changes during an active validation and for already validated photos.

See the Core regression tests for group persistence and validation recovery scenarios.

Companion renaming stores its immutable plan and monotonic file states in project_state.
The active rename blocks classification and validation until resumed or safely abandoned before
any file intent. Catalog paths, group membership and selection remap in one final transaction.
Filesystem access remains in Core; the store only journals intent and updates metadata.

Schema 5 stores the list of import folders and their individual recursion settings in
project_state. Each inventory row retains its source folder, including after export.
Older projects are backed up before migration and initially retain their original
single source. A project can have zero sources after removing the last folder.

Schema 4 adds stable category identities and positions 0–9 while retaining earlier file journals.
Opening schema 1, 2 or 3 first creates a unique backup of the entire project, then migrates in a
transaction. Immediate recycling removes catalog entries, group members, validated-path records
and selection together only after verified completion. Unknown filesystem availability is never
interpreted as proof that a source was removed.

Catalog creation/replacement and batch decisions reuse prepared commands and parameters inside the
same atomic transactions. Nulls still reach SQLite as DBNull so schema constraints and rollback
behavior are preserved. Durability, exclusive leases, and journal validation are unchanged.

Category settings are application-wide in per-user JSON with atomic replacement and conflict
detection. Deleted IDs persist separately from shortcut positions; project reconciliation clears
only remembered deletions and preserves unknown identities from another profile. Settings changes
do not alter an already-authorized export snapshot. New export finalization supports partial pair
actions and sidecars while retaining remaining RAW references as anomalies when a JPEG is removed.
