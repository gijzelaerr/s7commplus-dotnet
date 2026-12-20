"""Print the Python client's get_comments() on an emulator.

One line per comment, "name<TAB>languages<TAB>comment<TAB>find(name, de-DE)", sorted by name,
then "find<TAB>query<TAB>result" for a few find() lookups. EmulatorTest compares the .NET client
with this.

usage: comments.py PORT
"""

import sys

from s7commplus import Client

QUERIES = ["DB1.level", "DB1.limits[1]", "DB1.motor.speed", "DB3.speed", "IArea.Drive.current", "DB9.x", "IArea.Stop"]


def main() -> None:
    # the comments are not all ASCII; Windows would print them in its ANSI code page
    sys.stdout.reconfigure(encoding="utf-8")  # type: ignore[union-attr]
    client = Client()
    client.connect("127.0.0.1", port=int(sys.argv[1]))
    try:
        comments = client.get_comments()
    finally:
        client.disconnect()
    print("present\t" + ",".join(comments.languages_present))
    for name in sorted(comments):
        languages = ",".join(comments.languages(name))
        print(f"{name}\t{languages}\t{comments[name]}\t{comments.find(name, 'de-DE')}")
    for query in QUERIES:
        print(f"find\t{query}\t{comments.find(query)}")


if __name__ == "__main__":
    main()
