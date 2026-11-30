# Third-party notices

dotTUI is licensed under the MIT licence (see `LICENSE`). It includes or derives from the third-party works listed here. Each is used under
its own licence, reproduced below. This file is shipped in every dotTUI NuGet package.

| Work | Where it is used | Licence |
|---|---|---|
| pi | Parts of `DotTui` and `DotTui.Documents` are C# ports of pi's terminal UI code | MIT |
| Oklab and OKHSL reference implementation | `DotTui`, colour space conversions | MIT |
| Unicode Character Database 17.0.0 | `DotTui`, tables generated from the data files | Unicode License V3 |
| xterm.js and its fit addon | `DotTui.Web`, embedded unmodified as the browser terminal | MIT |
| TextMate grammars | `DotTui.TextMate`, embedded unmodified | MIT and BSD-3-Clause, see below |
| CommonMark specification examples | The source repository only, as test data; in no package | CC BY-SA 4.0 |

## pi

Source: https://github.com/earendil-works/pi

Several parts of dotTUI are ports to C# of code from pi's `packages/tui`, written so that dotTUI behaves as
pi does. They include the kill ring, word boundaries, the visual line map and other editor behaviour, fuzzy
matching, styled text wrapping, key names and key bindings, colour parsing and mixing, the select and
settings lists, the loading indicator, and the pi Markdown layout. Source files that hold such a port say so
in a comment.

```text
MIT License

Copyright (c) 2025 Mario Zechner

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

## Oklab and OKHSL reference implementation (Bjorn Ottosson)

Source: https://bottosson.github.io/posts/colorpicker/

The Oklab, OKLCH and OKHSL conversions in `src/DotTui/Styling/ColorSpaces.cs` and
`src/DotTui/Styling/OkColorSpaces.cs` are a port, through pi's `packages/tui/src/oklab.ts`, of this reference
implementation.

```text
MIT License

Copyright (c) 2021 Bjorn Ottosson

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

## Unicode Character Database 17.0.0

Source: https://www.unicode.org/Public/17.0.0/ucd/

`DotTui` embeds binary tables generated from the Unicode data files listed in
`data/unicode/17.0.0/provenance.txt`. The data files themselves, and the Unicode conformance test files, are
in the source repository only.

```text
UNICODE LICENSE V3

COPYRIGHT AND PERMISSION NOTICE

Copyright © 1991-2026 Unicode, Inc.

NOTICE TO USER: Carefully read the following legal agreement. BY
DOWNLOADING, INSTALLING, COPYING OR OTHERWISE USING DATA FILES, AND/OR
SOFTWARE, YOU UNEQUIVOCALLY ACCEPT, AND AGREE TO BE BOUND BY, ALL OF THE
TERMS AND CONDITIONS OF THIS AGREEMENT. IF YOU DO NOT AGREE, DO NOT
DOWNLOAD, INSTALL, COPY, DISTRIBUTE OR USE THE DATA FILES OR SOFTWARE.

Permission is hereby granted, free of charge, to any person obtaining a
copy of data files and any associated documentation (the "Data Files") or
software and any associated documentation (the "Software") to deal in the
Data Files or Software without restriction, including without limitation
the rights to use, copy, modify, merge, publish, distribute, and/or sell
copies of the Data Files or Software, and to permit persons to whom the
Data Files or Software are furnished to do so, provided that either (a)
this copyright and permission notice appear with all copies of the Data
Files or Software, or (b) this copyright and permission notice appear in
associated Documentation.

THE DATA FILES AND SOFTWARE ARE PROVIDED "AS IS", WITHOUT WARRANTY OF ANY
KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF
MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT OF
THIRD PARTY RIGHTS.

IN NO EVENT SHALL THE COPYRIGHT HOLDER OR HOLDERS INCLUDED IN THIS NOTICE
BE LIABLE FOR ANY CLAIM, OR ANY SPECIAL INDIRECT OR CONSEQUENTIAL DAMAGES,
OR ANY DAMAGES WHATSOEVER RESULTING FROM LOSS OF USE, DATA OR PROFITS,
WHETHER IN AN ACTION OF CONTRACT, NEGLIGENCE OR OTHER TORTIOUS ACTION,
ARISING OUT OF OR IN CONNECTION WITH THE USE OR PERFORMANCE OF THE DATA
FILES OR SOFTWARE.

Except as contained in this notice, the name of a copyright holder shall
not be used in advertising or otherwise to promote the sale, use or other
dealings in these Data Files or Software without prior written
authorization of the copyright holder.
```

## xterm.js

Source: https://github.com/xtermjs/xterm.js (npm packages `@xterm/xterm` and `@xterm/addon-fit`)

`DotTui.Web` embeds `xterm.js`, `xterm.css` and `addon-fit.js` unmodified. The versions and checksums are in
`data/web/xterm/manifest.json`.

```text
xterm.js client files vendored under data/web/xterm/ are redistributed under the MIT licence.
Upstream: https://github.com/xtermjs/xterm.js (npm packages @xterm/xterm and @xterm/addon-fit).

==== @xterm/xterm (xterm.js, xterm.css) ====

Copyright (c) 2017-2019, The xterm.js authors (https://github.com/xtermjs/xterm.js)
Copyright (c) 2014-2016, SourceLair Private Company (https://www.sourcelair.com)
Copyright (c) 2012-2013, Christopher Jeffrey (https://github.com/chjj/)

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in
all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
THE SOFTWARE.

==== @xterm/addon-fit (addon-fit.js) ====

Copyright (c) 2019, The xterm.js authors (https://github.com/xtermjs/xterm.js)

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in
all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
THE SOFTWARE.
```

## TextMate grammars

`DotTui.TextMate` embeds grammar files copied unmodified from the Visual Studio Code repository and from the
grammars' own upstream repositories. Each grammar's source, licence and full notice are in
`data/textmate/LICENSES.md`, which is shipped in the `DotTui.TextMate` package as
`TEXTMATE-GRAMMAR-LICENSES.md`.

## CommonMark specification examples

Source: https://github.com/commonmark/commonmark-spec, version 0.31.2

`data/commonmark/0.31.2/spec.json` holds the examples of the CommonMark specification. dotTUI's tests run its
Markdown parser against them. The file is in the source repository only and is in no package.

The CommonMark specification is Copyright (C) 2014-16 John MacFarlane and is released under the Creative
Commons CC BY-SA 4.0 licence: https://creativecommons.org/licenses/by-sa/4.0/
