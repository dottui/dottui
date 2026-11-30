# Test fixtures

## fuzzy-scores.json

Scores recorded from pi's fuzzy matcher so `FuzzyTests` can prove dotTUI's `Fuzzy.Match` agrees with pi.

- Source repository: <https://github.com/earendil-works/pi>, commit `147b502`.
- Source file: `packages/tui/src/fuzzy.ts` (`fuzzyMatch`).
- Content: the cross product of 20 queries and 10 texts (200 rows), each
  `{"query", "text", "isMatch", "score"}`. Lower scores are better; a non-match has score 0.
- Recorded once with a throwaway script (not committed) that imports `fuzzy.ts` and writes the rows:
  `mise exec node@24 -- node --experimental-strip-types /tmp/record-fuzzy.mts`.
  dotTUI's build and tests never run Node.
