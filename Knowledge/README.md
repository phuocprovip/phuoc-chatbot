# Knowledge base

Everything Phuoc-AI knows about you comes from the `.md` files in this folder. This README is not ingested.

## How to write facts

- One topic per file; the file name becomes the chunk's category (`career.md` → `career`).
- Use headings. Each heading section becomes one searchable chunk, and its heading path
  ("Career > Current job") is kept with it, so a good heading helps retrieval.
- Write plain, specific sentences: "Phuoc has worked at X as a .NET developer since 2023."
  Avoid fragments like "X, 2023" that only make sense next to other text.
- Text inside `<!-- -->` comments is ignored, so the hints in each file never reach the bot.
- Leave out anything you would not want the bot to tell other people.

## Load changes into the database

```bash
dotnet run -- ingest
```

Run it after every edit. Unchanged sections are skipped, edited ones are re-embedded,
and deleted sections or files are removed from the database.
