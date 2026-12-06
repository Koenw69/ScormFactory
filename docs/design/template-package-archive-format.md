# Template package archive format

The Template Designer uses a single-package ZIP as a transport wrapper. It does not change the
library's format 1.0 package contract or add fields to `metadata.json`.

## Structure

Every file is stored below one top-level `package/` directory. The directory contains the package's
`metadata.json` and package files at the same relative paths they use in the library:

```text
template-id-1.0.0.zip
└── package/
    ├── metadata.json
    ├── page.sbn
    ├── schema.json
    ├── thumbnail.svg
    └── examples/
        ├── standard.json
        ├── minimal.json
        ├── extensive.json
        └── invalid.json
```

Archives with files outside `package/`, multiple packages, absolute paths, traversal segments,
backslashes, duplicate/case-colliding paths, or symbolic-link entries are rejected. The importer
limits archives to 256 entries, 20 MiB per file, 100 MiB total uncompressed data, and 512 characters
per path, and rejects compressed archives larger than 120 MiB. Declared file paths and metadata are
checked against the template format 1.0 contract.
Extraction occurs in a private staging directory and is moved into the app-owned draft area only
after the package passes structural checks and its identity is found to be collision-free.

Export keeps the package's library identity and files, but omits `validation.json`: its fingerprint
and author-recorded browser checks must not be presented as evidence for another library snapshot.
Import always sets `enabled` to `false` and discards any validation evidence. Importing executable
content requires an explicit confirmation; the imported package remains an isolated draft and is not
activated or written to the configured library.

To activate an imported draft, explicitly publish it as a new, non-colliding identity, then select the
published library entry and enable it separately after local validation. Neither operation creates
browser validation evidence; see the [authoring guide](../template-library-authoring.md).

The application still treats template HTML and JavaScript as trusted author content. The archive
wrapper prevents path traversal and resource-exhaustion attacks during package extraction; it does not
sandbox code that a trusted author later enables and uses in a course.
