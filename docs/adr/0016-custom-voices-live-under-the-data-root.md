# Custom voices live under the data root, not the application folder

A custom voice is user data: it must survive an application upgrade, and the portable bundle is
upgraded by replacing its folder. The application folder's voice catalogs therefore stay read-only
shipped rows (`BuiltIn: true`), while user voices live under `<data>/voices/<provider>/`
(`BuiltIn: false`); a provider's catalog is its shipped rows plus that area, and its package
revision hashes both. Nothing under the voice area is conversion work, so cleanup and discard never
delete it, and v3 only reserves the area — import and export UI is v5 work.

## Consequences

- The portable bundle reserves nothing for voices, so unzipping a newer version over the folder
  cannot delete one.
- Presence in the catalog, not the folder listing alone, decides that a voice exists: a package
  in the area with malformed metadata is reported and converts nothing, never guessed at.
