# Feedback form

Everyone signed in to an institution can open **Send feedback** in the sidebar (`/feedback`). `POST /api/v1/feedback` emails the message; nothing is stored in the database, so no migration is needed.

- Subject: `Feedback from EDUVERSE - <institution name>`.
- The institution, name and email address come from the signed-in account. Replies go to that person.
- Messages are limited to 2000 characters and five per person per hour. The count is kept in memory by each API process.
- Platform Super Admins have no institution, so they do not see the form.

| Setting | Meaning |
|---|---|
| `Feedback:To` | Address that receives feedback. |
| `Feedback:Smtp:From`, `:Username` | Sending account. For Gmail, both are the full address. |
| `Feedback:Smtp:Host`, `:Port` (default 587) | Mail server, for example `smtp.gmail.com`. TLS is required. |
| `Feedback:Smtp:Password` | For Gmail, an app password. Keep it in secret storage, never in Git. |
| `Feedback:Smtp:PickupDirectory` | **Local testing only** (requires a localhost `PasswordReset:Url`): saves `.eml` files instead of sending. |

Until these are set, the form says feedback email is not set up and sends nothing. This mail account is separate from `PasswordReset:Smtp:*`.

On a development computer, run this in your own terminal:

```
dotnet user-secrets set "Feedback:Smtp:Password" "<app password>" --project src/EduVerse.Api
```

On a server, use environment variables such as `Feedback__Smtp__Password`.
