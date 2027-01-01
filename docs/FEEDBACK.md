# Feedback form

Everyone signed in to an institution can open **Send feedback** in the sidebar (`/feedback`). `POST /api/v1/feedback` stores the message encrypted, then emails it.

- Subject: `Feedback from EDUVERSE - <institution name>`.
- The institution, name and email address come from the signed-in account. Replies go to that person.
- Messages are limited to 2000 characters and five per person per hour. The count is kept in memory by each API process.
- If the email cannot be sent, the message is still stored and shown as **Not emailed**. It is not retried.

Platform Super Admins use **Feedback** in the sidebar (`/platform/feedback`) to set the mail account, send a test email and read the latest 100 messages. The saved password is never shown. It must be entered again when the sending address, server or port changes.

## Setting up

1. Apply `database/migrations/030_feedback_storage.sql` before deploying this version.
2. Create an encryption key: 32 random bytes in base64, for example with `openssl rand -base64 32`.
3. Give it to the API as `Encryption:Key`: user secrets on a development computer, `Encryption__Key` in the API environment file on a server. Restart the API.
4. Sign in as Super Admin, open **Feedback**, save the mail settings and send a test email. For Gmail, use `smtp.gmail.com`, port 587 and an app password.

Without a valid key, feedback and mail settings are refused.

## What is encrypted

The whole mail account, and each message with its sender and institution name, use AES-256-GCM. The institution ID, time and delivery result are not encrypted.

**Back up the key separately from the database.** If it is lost or replaced, saved settings and messages cannot be read. There is no key rotation yet. The key is never written to the database or to logs, so a stolen database copy alone does not reveal these details; someone who controls the API server can still read them.

| Setting | Meaning |
|---|---|
| `Encryption:Key` | 32 random bytes in base64. Keep it in secret storage, never in Git. |
| `Feedback:PickupDirectory` | **Local testing only** (requires a localhost `PasswordReset:Url`): saves `.eml` files instead of sending. |

This mail account is separate from `PasswordReset:Smtp:*`.
