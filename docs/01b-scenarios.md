# Step 1b — The Whole Flow, Scenario by Scenario

> This doc tells **one continuous story** with concrete names and IDs.
> Goal: you should be able to *picture* every actor and what they hold at each moment.

---

## The cast (memorize these — used throughout)

| Who | What | Concrete value |
|---|---|---|
| **You** | The SaaS publisher | Company "TaskFlow", tenant `taskflow.onmicrosoft.com` |
| Your tenant ID | Your Entra directory GUID | `1111-aaaa` (your home tenant) |
| Your app | The registered app | Client ID `app-9999` |
| Your scope | Permission users grant | `api://app-9999/access_as_user` |
| **Customer A** | A company that signs up | "Contoso", tenant `contoso.onmicrosoft.com`, tid `2222-bbbb` |
| Contoso admin | Their IT admin | `admin@contoso.com`, oid `oid-A1` |
| Contoso user | A normal employee | `alice@contoso.com`, oid `oid-A2` |
| **Customer B** | Another company | "Fabrikam", tenant `fabrikam.onmicrosoft.com`, tid `3333-cccc` |
| Fabrikam user | A normal employee | `bob@fabrikam.com`, oid `oid-B1` |

Keep this table in mind. Every scenario below references these exact values.

---

## Scenario 0 — Before anything: you build TaskFlow (one-time, by YOU)

You register **one** app in **your** tenant (`taskflow.onmicrosoft.com`).

```mermaid
flowchart LR
    You["You (TaskFlow)"] -->|"register app once"| AR["App Registration<br/>Client ID: app-9999<br/>Multi-tenant: YES<br/>Scope: access_as_user<br/>Roles: OrgAdmin, Member<br/>Redirect: https://taskflow.com/signin-oidc"]
    AR --> Home["Lives in tenant 1111-aaaa"]
    style AR fill:#cfe8ff,stroke:#0366d6
```

**State of the world now:**
- Your DB: `Orgs` table is **empty**. No customers yet.
- Entra: app `app-9999` exists only in tenant `1111-aaaa`.

> Nothing about Contoso or Fabrikam exists in your system yet.

---

## Scenario 1 — Contoso onboards (admin consent)

`admin@contoso.com` discovers TaskFlow and clicks **"Connect your organization"**.

### Step-by-step

```mermaid
sequenceDiagram
    autonumber
    participant Admin as admin@contoso.com
    participant TF as TaskFlow web app
    participant Entra as Entra ID
    participant DB as TaskFlow DB

    Admin->>TF: Click "Connect your org"
    TF->>Admin: 302 redirect to admin-consent URL
    Note right of TF: https://login.microsoftonline.com/<br/>organizations/adminconsent<br/>?client_id=app-9999<br/>&redirect_uri=https://taskflow.com/onboard/callback<br/>&state=xyz
    Admin->>Entra: Follows the URL, signs in as Contoso admin
    Entra->>Admin: "TaskFlow wants: sign you in, read your profile. Approve for Contoso?"
    Admin->>Entra: Approve
    Entra->>Entra: Create Service Principal for app-9999 in tenant 2222-bbbb
    Entra->>TF: 302 to callback?tenant=2222-bbbb&admin_consent=True&state=xyz
    TF->>TF: Verify state=xyz (CSRF check)
    TF->>DB: INSERT Org(tid=2222-bbbb, name="Contoso", status=Active)
    TF->>Admin: "Contoso is connected Invite your team."
```

### What changed

| Before | After |
|---|---|
| Contoso tenant: no TaskFlow SP | Contoso tenant `2222-bbbb`: **SP for app-9999 created** |
| Your DB `Orgs`: empty | Your DB `Orgs`: `(tid=2222-bbbb, name=Contoso)` |

> **This is the whole point of onboarding.** One row in your DB + one SP in their tenant. Now Contoso users are allowed in.

---

## Scenario 2 — Alice (a normal Contoso user) signs in

`alice@contoso.com` goes to `https://taskflow.com` and clicks **Sign in**.

```mermaid
sequenceDiagram
    autonumber
    participant Alice as alice@contoso.com
    participant TF as TaskFlow web app
    participant Entra as Entra ID
    participant DB as TaskFlow DB

    Alice->>TF: GET https://taskflow.com
    TF->>Alice: 302 to /organizations/oauth2/v2.0/authorize<br/>?client_id=app-9999&scope=openid api://app-9999/access_as_user
    Alice->>Entra: Sign in (alice@contoso.com + MFA)
    Note right of Entra: Alice already covered by<br/>admin consent — NO consent prompt
    Entra->>TF: 302 to /signin-oidc?code=AUTH_CODE
    TF->>Entra: POST /token (exchange AUTH_CODE)
    Entra->>TF: ID token + Access token
    Note right of TF: Token claims:<br/>tid = 2222-bbbb<br/>oid = oid-A2<br/>name = Alice<br/>scp = access_as_user
    TF->>TF: Validate signature, issuer, audience, expiry
    TF->>DB: Is tid=2222-bbbb in Orgs? YES (Contoso)
    TF->>DB: Upsert User(tid=2222-bbbb, oid=oid-A2, name=Alice)
    TF->>Alice: Signed in, scoped to Contoso
```

### The critical check (step 9)
TaskFlow asks: **"Is `tid=2222-bbbb` an onboarded Org?"** → Yes → allow.

> Because Contoso onboarded in Scenario 1, Alice gets in with **no consent prompt of her own**. Admin consent covered the whole org.

---

## Scenario 3 — Bob from Fabrikam tries to sign in, but Fabrikam NEVER onboarded

`bob@fabrikam.com` somehow finds your sign-in URL and tries to log in.

```mermaid
sequenceDiagram
    autonumber
    participant Bob as bob@fabrikam.com
    participant TF as TaskFlow web app
    participant Entra as Entra ID
    participant DB as TaskFlow DB

    Bob->>TF: Clicks Sign in
    TF->>Entra: 302 to /organizations/authorize
    Bob->>Entra: Sign in (bob@fabrikam.com)
    Note right of Entra: Because endpoint is /organizations,<br/>Entra is willing to issue a token<br/>for ANY tenant — including Fabrikam
    Entra->>Bob: "TaskFlow wants to sign you in" (user consent)
    Bob->>Entra: Approve
    Entra->>TF: code -> token with tid = 3333-cccc, oid = oid-B1
    TF->>TF: Validate signature/issuer/audience     TF->>DB: Is tid=3333-cccc in Orgs? NO
    TF->>Bob: 401 / "Your organization hasn't been onboarded.<br/>Ask your admin to connect Fabrikam."
```

### THE most important lesson
- Entra alone says **"Bob is a valid user from a valid tenant"** — true!
- But **your app** must add the extra rule: **"...and that tenant must be in my `Orgs` table."**
- Without that check, *anyone in the world with an Entra account could sign into your app.* That's the `/organizations` foot-gun.

> Entra answers **"who are you?"**. Your app answers **"are you allowed here?"**.

---

## Scenario 4 — Fabrikam onboards properly, then Bob gets in

Bob tells his admin. Fabrikam admin runs the same onboarding as Scenario 1.

```mermaid
sequenceDiagram
    autonumber
    participant FAdmin as admin@fabrikam.com
    participant TF as TaskFlow
    participant Entra as Entra ID
    participant DB as DB

    FAdmin->>Entra: admin-consent for app-9999
    Entra->>Entra: Create SP in tenant 3333-cccc
    Entra->>TF: callback?tenant=3333-cccc
    TF->>DB: INSERT Org(tid=3333-cccc, name="Fabrikam")
    Note over Bob2: Now Bob retries...
    participant Bob2 as bob@fabrikam.com
    Bob2->>TF: Sign in
    TF->>DB: Is tid=3333-cccc in Orgs? YES now
    TF->>Bob2: Signed in, scoped to Fabrikam
```

**Your DB `Orgs` now:**

| tid | name | status |
|---|---|---|
| 2222-bbbb | Contoso | Active |
| 3333-cccc | Fabrikam | Active |

---

## Scenario 5 — Data isolation: Alice and Bob both create a "Project"

Both sign in, both hit the same code, same database. How do they stay separate?

```mermaid
flowchart TB
    Alice["alice@contoso.com<br/>token tid=2222-bbbb"] -->|"POST /projects 'Q3 Plan'"| API
    Bob["bob@fabrikam.com<br/>token tid=3333-cccc"] -->|"POST /projects 'Roadmap'"| API
    API["TaskFlow API<br/>reads tid from token"]
    API -->|"INSERT (OrgId=2222-bbbb)"| DB[("Projects table")]
    API -->|"INSERT (OrgId=3333-cccc)"| DB
```

**Projects table:**

| id | name | OrgId |
|---|---|---|
| 1 | Q3 Plan | 2222-bbbb |
| 2 | Roadmap | 3333-cccc |

When Alice later does `GET /projects`, the API runs:
```sql
SELECT * FROM Projects WHERE OrgId = '2222-bbbb'  -- tid from Alice's token
```
She sees **only "Q3 Plan"**. She can never see Fabrikam's "Roadmap" — even though it's the same table, same code, same server.

> Isolation = **every query filtered by the `tid` from the current token.** Never let the client pick the OrgId; always take it from the validated token.

---

## Scenario 6 — Roles inside an org (OrgAdmin vs Member)

In Contoso, Alice is an `OrgAdmin`, her colleague Carol is a `Member`.

```mermaid
flowchart TB
    Alice["alice@contoso.com<br/>roles: ['OrgAdmin']"] -->|"DELETE /projects/1"| Check
    Carol["carol@contoso.com<br/>roles: ['Member']"] -->|"DELETE /projects/1"| Check
    Check{"Does token contain<br/>role 'OrgAdmin'?"}
    Check -- Alice: yes --> Allow["Deleted"]
    Check -- Carol: no --> Deny["403 Forbidden"]
```

- Both are in the **same org** (same `tid`), so both pass the tenant check.
- But the **action** is gated by the `roles` claim: only `OrgAdmin` can delete.
- In ASP.NET Core this is one attribute: `[Authorize(Roles = "OrgAdmin")]`.

> `tid` decides **which org's data**. `roles` decides **what you can do within it**.

---

## The whole story in one picture

```mermaid
flowchart TB
    subgraph Phase1["1 Onboard (per org, once, by admin)"]
        O1["Admin consent"] --> O2["SP created in customer tenant"] --> O3["Org row in your DB"]
    end
    subgraph Phase2["2 Sign in (per user, every time)"]
        S1["User authenticates at /organizations"] --> S2["App gets token (tid, oid, roles)"] --> S3["Check tid ∈ Orgs?"]
        S3 -- No --> S4["401 not onboarded"]
        S3 -- Yes --> S5["Session scoped to that org"]
    end
    subgraph Phase3["3 Use the app (per request)"]
        U1["Read tid from token"] --> U2["Filter all queries by OrgId=tid"] --> U3["Check roles for the action"]
    end
    Phase1 --> Phase2 --> Phase3
```

---

## Recap: who answers which question

| Question | Answered by | Using |
|---|---|---|
| "Who is this user?" | Entra ID | ID token (`oid`, `name`) |
| "Which org are they from?" | Entra ID | `tid` claim |
| "Is that org allowed in my app?" | **Your app** | `Orgs` table lookup on `tid` |
| "Which data can they see?" | **Your app** | `WHERE OrgId = tid` |
| "What action can they perform?" | **Your app** | `roles` claim check |

> Entra handles **authentication** (who). Your app handles **authorization + tenancy** (allowed? which org? what data? what action?).

---

## Self-check (answer without scrolling up)

1. In Scenario 3, Entra happily issued Bob a valid token. Why did TaskFlow still reject him?
2. Why did Alice in Scenario 2 NOT see a consent prompt, but Bob in Scenario 3 did?
3. In Scenario 5, what stops Alice from reading Fabrikam's "Roadmap" project?
4. In Scenario 6, both Alice and Carol passed the tenant check. What made the DELETE differ?
5. Where does the `OrgId` for a new row come from — the request body or the token? Why does it matter?

If any are fuzzy, tell me the number and I'll expand that scenario. Otherwise say **"go to Step 2"** for the tenancy-model + schema design.
