#!/usr/bin/env python3
"""Write a VSTest .runsettings file that applies the test filter in a file.

Usage: filter_to_runsettings.py <filter-file> <runsettings-out>

The sharded Core test jobs used to pass the shard filter on the dotnet test
command line (--filter "..."). The last shard's exclude filter lists every
unit assigned to the other shards and is about 55 KB, which is over the
Windows command-line limit (32,767 characters). Git Bash on windows-latest
then fails to start dotnet with "Argument list too long" (exit code 126).
Passing the same filter as <TestCaseFilter> in a .runsettings file keeps the
command line short on every platform, however long the filter grows.
"""
import sys
from xml.sax.saxutils import escape


def main():
    if len(sys.argv) != 3:
        sys.exit(__doc__)
    src, dst = sys.argv[1], sys.argv[2]
    with open(src, encoding="utf-8") as fh:
        filt = fh.read().strip()
    if not filt:
        # An empty filter would run every test in every shard.
        sys.exit(f"empty test filter in {src}")
    xml = (
        '<?xml version="1.0" encoding="utf-8"?>\n'
        "<RunSettings>\n"
        "  <RunConfiguration>\n"
        f"    <TestCaseFilter>{escape(filt)}</TestCaseFilter>\n"
        "  </RunConfiguration>\n"
        "</RunSettings>\n"
    )
    with open(dst, "w", encoding="utf-8", newline="\n") as fh:
        fh.write(xml)


if __name__ == "__main__":
    main()
