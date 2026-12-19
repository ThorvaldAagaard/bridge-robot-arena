# Send mail from ABRA

Mail is optional. Without it everything works, and you find the results in Match Control and on the live page.

ABRA sends mail through [Resend](https://resend.com), a service on the internet. An ordinary mail server (SMTP) cannot be used at the moment.

## Who gets mail?

| Who | When | What you need |
|---|---|---|
| You | Somebody asks for a match on the live page. A match has stood still for five minutes because of a problem | Your address in `.env` |
| Those who ask for a match on the live page, if they write their address | The match starts, ends with a result, or is stopped | Nothing more |
| A robot's owner | The robot has stopped a match for five minutes. Also the result, when you tick **Mail the owners the result** for the match | The owner's address on the robot's card |

The results come with the match as a PBN file and a link to the match among the past matches. The link uses `LIVE_PAGE_URL`, so set that to an
address the owners can open. If ABRA posts matches on Discord, those who ask for a match are not mailed the start and the result: they see them there.

## Set it up

You need an internet domain of your own, such as `example.org`, and must be able to change its DNS records.

1. Make an account at [resend.com](https://resend.com). The free plan allows 100 mails a day and 3,000 a month; see
   [their limits](https://resend.com/docs/knowledge-base/account-quotas-and-limits).
2. In Resend, open **Domains** and add your domain. Resend shows some DNS records: copy them to the company where you have the domain. Wait
   until Resend says that the domain is verified.
3. In Resend, open **API Keys** and make a key. It only needs permission to send. Copy it at once, because it is shown only this time.
4. Write this in the file `.env`, beside `docker-compose.yml`:

   ```
   RESEND_API_KEY=the-key-from-Resend
   REQUEST_MAIL_FROM=ABRA <abra@example.org>
   REQUEST_MAIL_NOTIFY=you@example.org
   ```

   The sender must be at the domain you verified. The part before `@` can be anything.
5. Start ABRA again in the same folder:

   ```
   docker compose up -d
   ```

**Only want to try it?** Without a domain you can write `REQUEST_MAIL_FROM=onboarding@resend.dev`. Resend then only sends to the address you made
your account with.

Keep the key to yourself: whoever has it can send mail in your name. Do not share the file `.env`.

## The settings

All are written in `.env`. Only the first two are needed.

| Setting | What it is |
|---|---|
| `RESEND_API_KEY` | The key from Resend |
| `REQUEST_MAIL_FROM` | The sender: `ABRA <abra@example.org>` |
| `REQUEST_MAIL_NOTIFY` | Your own address. Without it, your mails go to `REQUEST_MAIL_BCC` |
| `REQUEST_MAIL_REPLY_TO` | Where answers go, if people should not write to the sender |
| `REQUEST_MAIL_BCC` | An address that gets a hidden copy of the results |
| `MATCH_CONTROL_URL` | The address of Match Control, for the link in the mails to you |

## A robot's owner

On the page **Robots**, find the line **owner** on the robot's card and press **Change…**. Write a name and an address:

```
Anna <anna@example.org>
```

A name or an address alone will do, and you can write up to five addresses with commas between them. Ask the owner first. ABRA keeps the
address in your `data` folder and does not show it on the live page.

To send the result of a match, tick **Mail the owners the result** on the form for a new match, or when you accept a request. It can only be
ticked when one of the robots has an owner with an address. The mail has the PBN file, and the robot's own logs where ABRA can read them.
Each robot gets one mail, to all its addresses together. If the same address owns both robots, it gets one mail about both.

## Nothing arrives?

Look in ABRA's log. It tells about each mail, and what Resend answered:

```
docker compose logs match-control | grep "mail"
```

In Windows PowerShell, write `Select-String mail` instead of `grep "mail"`.

| The log says | What to do |
|---|---|
| Nothing about mail | Nobody has been due a mail yet, or the two settings are missing. The robots' cards say **mail is off** if they are |
| `Resend 401` | The key is wrong. Copy it again, without spaces |
| `Resend 403` | The sender is not at a domain you have verified, or you use `onboarding@resend.dev` to write to others |
| `Resend 429` | Too many mails for your plan. ABRA tries again by itself |
| The mail was sent | Look in the spam folder, and in Resend under **Emails** |

Matches that had already ended when you turned mail on are not mailed.
