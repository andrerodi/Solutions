# Third-party notices

The S7comm-Plus connector (`AndRod.Solutions.Infrastructure.S7Plus`) uses the components below. Licenses were taken
from the NuGet package metadata (`.nuspec`) of the resolved versions.

## S7CommPlusDriver (LGPL-3.0-or-later)

- Package: `DotNetProjects.S7CommPlusDriver` 6.3.3
- License: GNU Lesser General Public License v3.0 or later (`LGPL-3.0-or-later`), https://www.gnu.org/licenses/lgpl-3.0.html
- Source: https://github.com/dotnetprojects/S7CommPlusDriver

The library is shipped **unmodified** and as a **separate, replaceable DLL** (`S7CommPlusDriver.dll`) next to the
application. It must not be merged into another assembly, published as a single file, or trimmed/AOT-compiled together
with the application, so that it can be replaced with a modified version of the library. Its source code is available
at the URL above.

## Dependencies of S7CommPlusDriver

| Package                            | Version | License        | Source                                                  |
| ---------------------------------- | ------- | -------------- | ------------------------------------------------------- |
| `HarpoS7`                          | 1.2.0   | MIT            | https://github.com/bonk-dev/HarpoS7                     |
| `HarpoS7.PublicKeys`               | 1.2.0   | MIT            | https://github.com/bonk-dev/HarpoS7                     |
| `BouncyCastle.Cryptography`        | 2.7.0   | MIT            | https://github.com/bcgit/bc-csharp                      |
| `CommunityToolkit.HighPerformance` | 8.2.2   | MIT            | https://github.com/CommunityToolkit/dotnet              |
| `ZlibCore`                         | 2.0.2   | BSD-3-Clause   | https://github.com/cinderblocks/zlib.net                |
| `Isopoh.Cryptography.Argon2`       | 2.0.0   | CC BY 4.0      | https://github.com/mheyman/Isopoh.Cryptography.Argon2   |
| `Isopoh.Cryptography.Blake2b`      | 2.0.0   | CC BY 4.0      | https://github.com/mheyman/Isopoh.Cryptography.Argon2   |
| `Isopoh.Cryptography.SecureArray`  | 2.0.0   | CC BY 4.0      | https://github.com/mheyman/Isopoh.Cryptography.Argon2   |

The Isopoh packages carry their license as a file (`LICENSE`) in the package: "Isopoh.Cryptography.Argon2 by Michael
Heyman is licensed under a Creative Commons Attribution 4.0 International License,
http://creativecommons.org/licenses/by/4.0/".
