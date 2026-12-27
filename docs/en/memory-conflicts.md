# Resolving memory conflicts

Open **Settings → Memory storage**. If an entry changes differently on this computer and on the server, AIT keeps both versions separate. On the **Short memory** or **Long memory** card, select **Compare** for the conflict you want to review. Use the entry type and ID to distinguish conflicts. Unsaved connection settings do not apply.

- **Use local** keeps this computer's version and replaces the server version.
- **Use server** keeps the server version and replaces this computer's version.
- **Merge** saves the description you edit in **Merged content**, keeping the local labels and metadata. Review the text from both versions before confirming. Do not include secrets or redaction markers. Module descriptions are limited to 500 characters.

If one side says **Deleted**, choosing it removes the entry from both copies. Choosing the side that still has data restores the entry. Confirmation takes effect immediately. You do not need to save the connection form.

## Scope

- Short memory: Redis/Garnet or a relational database. Long memory: external databases with a local replica, including SQLite.
- Long memory catalog: modules, code maps, repository integrations, and module merge history. If the same name or path was created with different IDs, compare all the entries shown. The choice applies to the whole group, including which IDs to keep.
- **Merge** is only available for two editable descriptions in the same scope, including compatible module descriptions. Choose one side for deletions, test lessons, summaries with internal processing state, and structured data without an editable description. The business wiki and long memory in the main database do not use this mechanism.

If either version or the storage target changes, AIT rejects the old decision. Select **Reload**, compare again and make a new choice. If the server is unavailable, check connectivity, VPN access and permissions. An unreadable server is not treated as empty. If the conflict list hasn't updated, allow the next sync to finish. Do not remove the local copy to force a sync.

## API

Read `shortStatus.conflictDetails` or `longStatus.conflictDetails` from `GET /api/settings/memory-storage`. Use each value as a URL-encoded `key`; `level` is `Short` or `Long`.

1. `GET /api/settings/memory-storage/conflicts/{level}/{key}` returns `entity`, `version`, `local`, `server`, `canMerge` and `maxDescriptionLength`. An empty array means deletion. Previews mask secrets and exclude connection settings and internal recovery data.
2. `POST /api/settings/memory-storage/conflicts/{level}/{key}/resolve` accepts the preview's `version` and a `choice` (`Local`, `Server` or `Merge`). Send `description` only for `Merge`.

HTTP 400 means the choice or content is invalid, 409 requires a new review, and 503 means the copies could not be checked or saved. Do not automatically resubmit an old decision.
