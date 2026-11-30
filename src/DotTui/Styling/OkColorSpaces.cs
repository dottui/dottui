// SPDX-License-Identifier: MIT
//
// The Oklab and OKHSL conversions below are a port, through pi's packages/tui/src/oklab.ts, of Bjorn Ottosson's reference
// implementation (https://bottosson.github.io/posts/colorpicker/), used under the MIT licence:
//
// Copyright (c) 2021 Bjorn Ottosson
//
// Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation
// files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy,
// modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the
// Software is furnished to do so, subject to the following conditions: The above copyright notice and this permission notice
// shall be included in all copies or substantial portions of the Software. THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY
// OF ANY KIND, EXPRESS OR IMPLIED.

using System.Globalization;

namespace DotTui.Styling;

/// <summary>A colour in the Oklab perceptual space: lightness plus two opponent-colour axes.</summary>
/// <param name="L">Perceptual lightness, 0 (black) to 1 (white).</param>
/// <param name="A">The green-red axis; negative is greener, positive is redder.</param>
/// <param name="B">The blue-yellow axis; negative is bluer, positive is yellower.</param>
public readonly record struct Oklab(double L, double A, double B);

/// <summary>A colour in OKLCH, the polar form of Oklab.</summary>
/// <param name="L">Perceptual lightness, 0 (black) to 1 (white).</param>
/// <param name="C">Chroma, 0 for greys; about 0.4 is the most any sRGB colour reaches.</param>
/// <param name="H">Hue in degrees, 0 up to (not including) 360. Meaningless when <paramref name="C"/> is 0.</param>
public readonly record struct Oklch(double L, double C, double H);

/// <summary>A colour in OKHSL. Saturation is relative to the most the sRGB gamut allows at that hue and lightness, so every value is in gamut
/// and equal saturation looks equally colourful across hues and lightness.</summary>
/// <param name="H">Hue in degrees. 0 for greys.</param>
/// <param name="S">Saturation, 0 to 1.</param>
/// <param name="L">Lightness, 0 to 1. This is OKHSL's own lightness curve, not Oklab's <see cref="Oklab.L"/>.</param>
public readonly record struct Okhsl(double H, double S, double L);
