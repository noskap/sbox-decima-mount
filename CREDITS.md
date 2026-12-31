# Credits and licence

Decima Engine mount for s&box, copyright (C) 2026 noskap.

This program is free software: you can redistribute it and/or modify it under the terms of the GNU General Public
License as published by the Free Software Foundation, either version 3 of the License, or (at your option) any later
version. It comes with no warranty. The full text is in [LICENSE](LICENSE).

## Built on

The mount would not exist without the people who worked these games out first.

| Project | By | Licence | Used for |
|---|---|---|---|
| [Decima Workshop](https://github.com/ShadelessFox/decima-workshop) | ShadelessFox and contributors | GPL-3.0 | Death Stranding Director's Cut: archive and object formats, and the type dump `Code/Generated/TypeTables.cs` is made from |
| [Odradek](https://github.com/ShadelessFox/odradek) | ShadelessFox and contributors | GPL-3.0 | Death Stranding 2: the streaming graph, package, mesh, texture and physics formats, and the type dump `Code/Generated/TypeTables.cs` is made from |
| [ooz](https://github.com/powzix/ooz) | Powzix | GPL-3.0 or later | The Kraken decompressor in `Code/Formats/Oodle.cs` was worked out from it |
| [sbox-mgsv-mount](https://github.com/kippera/sbox-mgsv-mount) | kippera | none stated | `install.ps1` and `install.bat` are adapted from it |

The formats and the decompressor were rewritten in C# for s&box in December 2026. The type tables are converted directly
from the two dumps by `tools/make_types.py`.

## The games

Death Stranding and Death Stranding 2: On the Beach belong to their owners, who have nothing to do with this project.
No models, textures or other game files are included: the mount reads them from your own installed copies. The
repository does hold descriptions of the games' data types, and a list of Death Stranding 2 model names derived from
texture paths in the game.
