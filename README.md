# IMAP-AI-Sorter
An AI-powered IMAP email sorter built with C# and .NET. Uses LLM APIs and MailKit to automatically classify and route incoming emails into target folders.

## Windows tray app

The app runs as a Windows tray application. Double-click the icon next to the Windows clock to open the UI.

The UI shows the current worker status, recent activity, editable IMAP/API settings, and manual classification corrections.

## Local settings

Tracked defaults live in `src/imap-ai-sorter/appsettings.json`. Put private values into `src/imap-ai-sorter/appsettings.Local.json`; this file is loaded after the default config and is ignored by Git.

Use `src/imap-ai-sorter/appsettings.Local.example.json` as a template, or save once from the UI to create the local file.

## Sorting behavior

The worker reads the available IMAP folders on each processing cycle and asks the AI to choose the best existing folder. If none of the existing folders fits, the AI may return a short new folder name; the app creates that folder before moving the message.

To reduce topic splits, AI folder outputs are normalized against existing folder names (for example separators like `/`, `&`, spaces, and accents) before creating a new folder.

Manual corrections can be added through configuration. Matching rules are applied before the AI request, so they are useful for senders or domains that are often misclassified:

```json
{
  "ClassificationOverrides": {
    "Rules": [
      {
        "SenderDomain": "example.com",
        "TargetFolder": "Privat/Familie"
      },
      {
        "SenderContains": "newsletter@shop.example",
        "SubjectContains": "Rechnung",
        "TargetFolder": "Rechnungen"
      }
    ]
  }
}
```

Available match fields are `SenderContains`, `SenderDomain`, and `SubjectContains`. If several fields are set on one rule, all of them must match.

If you want to re-run sorting manually after a cycle has already completed, use **Korrekturen → INBOX erneut sortieren** in the UI.

The requested pass includes read messages in INBOX without first marking them unread. It uses the normal classification and move rules and does not revisit filed folders. Stop cancels a queued pass.
