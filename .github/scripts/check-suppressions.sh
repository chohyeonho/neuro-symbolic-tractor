#!/bin/sh
# Run at the root of a checkout. In C# files, the code both scanners read, a suppression names its rule and a reason: the legacy
# comment that silences every CodeQL query on a line fails, each Semgrep skip on a line (nosemgrep or nosem, any case) passes
# only as 'nosemgrep: rule-id -- reason', and each codeql[rule-id] (any case) needs its own reason. Prints each line
# that breaks this and exits non-zero if there is one; a grep that errors also fails.
set -e
tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
found() { git ls-files -z -- '*.cs' | xargs -0 -r sh -c 'grep -nHiE -e "$0" -- "$@"; [ $? -le 1 ]' "$1"; }
found '(^|[^[:alnum:]_])l[g]tm([^[:alnum:]_]|$)' > "$tmp/lgtm.txt"
found '(^|[^[:alnum:]_])nos[e]m(grep)?([^[:alnum:]_]|$)' > "$tmp/nosem.txt"
found 'c[o]deql\[' > "$tmp/codeql.txt"
{
  cat "$tmp/lgtm.txt"
  # Semgrep obeys the first skip on a line, so one well-formed skip must not vouch for a bare one beside it: blank out the
  # keyword of each well-formed skip, keeping its reason, and report the line if any skip keyword is left.
  awk '{
    s = tolower($0)
    while (match(s, /nos[e]m(grep)?:[[:space:]]*[a-z0-9_.-]+(,[[:space:]]*[a-z0-9_.-]+)*[[:space:]]+--[[:space:]]+[^[:space:]]/))
      s = substr(s, 1, RSTART - 1) "#" substr(s, RSTART + RLENGTH - 1)
    if (s ~ /(^|[^[:alnum:]_])nos[e]m(grep)?([^[:alnum:]_]|$)/) print
  }' "$tmp/nosem.txt"
  # Each codeql[rule-id] needs its own reason: words after it and before the next marker on the line.
  awk '{
    s = tolower($0)
    gsub(/c[o]deql\[[^]]+\]/, "\001", s)
    bad = s ~ /c[o]deql\[/
    n = split(s, part, "\001")
    for (i = 2; i <= n; i++) if (part[i] !~ /[[:alnum:]]/) bad = 1
    if (bad) print
  }' "$tmp/codeql.txt"
} > "$tmp/suppressions.txt" || true
cat "$tmp/suppressions.txt"
test ! -s "$tmp/suppressions.txt"
