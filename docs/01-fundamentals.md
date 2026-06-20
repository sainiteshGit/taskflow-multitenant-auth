# Step 1 — Multi-Tenant Auth on Azure: Fundamentals

> Goal of this doc: build a rock-solid mental model **before** writing any code or touching Azure.
> Stack target: ASP.NET Core (.NET 8) + `Microsoft.Identity.Web`.
> Tenancy model: **multi-tenant SaaS** — customer orgs onboard themselves; users from those orgs sign in.

---

## 0. The scenario in one paragraph

You (the publisher) run a SaaS web app. Other companies (customer orgs) sign up. Each customer org has its own users in its own Microsoft Entra ID directory. Your app must:

1. Let a customer admin **onboard their org** (one-time).
2. Let any user from that org **sign in**.
3. Know **which org** each request belongs to, and **isolate data** per org.
4. Support **roles** inside an org (e.g. OrgAdmin vs Member).

Microsoft Entra ID (formerly Azure AD) gives you all of this via a **multi-tenant app registration** + the **OpenID Connect / OAuth 2.0** protocols.

---

## 1. Core vocabulary

### 1.1 Tenant
An isolated directory of users, groups, and apps in Microsoft Entra ID. Every Microsoft 365 / Azure customer has one. Identified by a **Tenant ID** (GUID) and usually a domain like `contoso.onmicrosoft.com`.

> Mental model: **one tenant = one company's user database**, hosted by Microsoft.

```mermaid
flowchart LR
    subgraph Entra["Microsoft Entra ID (the global service)"]
        direction LR
        subgraph T1["Tenant: contoso.onmicrosoft.com"]
            U1["Users"]
            G1["Groups"]
            A1["Apps"]
        end
        subgraph T2["Tenant: fabrikam.onmicrosoft.com"]
            U2["Users"]
            G2["Groups"]
            A2["Apps"]
        end
        subgraph T3["Tenant: yourcompany.onmicrosoft.com (you)"]
            U3["Users"]
            G3["Groups"]
            A3["Apps"]
        end
    end
```

Each tenant is **completely isolated** from the others. Microsoft just hosts them all.

### 1.2 App Registration vs Service Principal — the #1 confusing thing

| Concept | What it is | Where it lives |
|---|---|---|
| **App Registration** | The *definition* / blueprint of your app: client ID, redirect URIs, secrets, declared scopes, declared app roles. | Only in **your** (publisher) tenant. Created **once**. |
| **Service Principal (SP)** | An *instance* of your app inside a tenant. Grants the app the ability to operate in that tenant. | One per tenant where the app is used (yours + every customer's). |

For a multi-tenant app, the picture looks like:

```mermaid
flowchart TB
    subgraph Pub["Your (publisher) tenant"]
        AR["App Registration<br/>(the blueprint)<br/>Client ID: abc-123<br/>Redirect URIs, Secrets,<br/>Scopes, App Roles"]
        SP0["Service Principal<br/>(instance in your tenant)"]
        AR -. defines .-> SP0
    end

    subgraph CA["Customer A tenant"]
        SPA["Service Principal<br/>for your app"]
    end
    subgraph CB["Customer B tenant"]
        SPB["Service Principal<br/>for your app"]
    end

    AR == "admin consent" ==> SPA
    AR == "admin consent" ==> SPB

    style AR fill:#cfe8ff,stroke:#0366d6
    style SP0 fill:#d4f4dd,stroke:#28a745
    style SPA fill:#d4f4dd,stroke:#28a745
    style SPB fill:#d4f4dd,stroke:#28a745
```

One **App Registration** in your tenant. One **Service Principal per tenant** that uses your app.

> **"Onboarding a customer org" at the identity layer literally means: a Service Principal for your app gets created in their tenant.**

### 1.3 The sign-in endpoints (determines who can sign in)

Sign-in happens at `https://login.microsoftonline.com/{X}/oauth2/v2.0/authorize`. The `{X}` controls audience:

| Endpoint `{X}` | Who can sign in | Use for |
|---|---|---|
| `{your-tenant-id}` | Only your employees | Internal tools (single-tenant) |
| `/organizations` | Any work/school account from any Entra tenant | **Multi-tenant SaaS ← you** |
| `/common` | Work/school **and** personal Microsoft accounts | Apps that also accept consumer accounts |
| `/consumers` | Personal Microsoft accounts only | Pure consumer apps |

You will use **`/organizations`**.

```mermaid
flowchart LR
    U1["Employee@yourcompany"] --> E1{"/{your-tid}"}
    U2["Alice@contoso"] --> E2{"/organizations"}
    U3["Bob@fabrikam"] --> E2
    U4["Employee@yourcompany"] --> E2
    U5["alice@outlook.com"] --> E3{"/common"}
    U6["Alice@contoso"] --> E3
    U7["alice@outlook.com"] --> E4{"/consumers"}

    E1 --> R1["In"]
    E2 --> R2["In"]
    E3 --> R3["In"]
    E4 --> R4["In"]

    U5 -. blocked .-> E1
    U2 -. blocked .-> E1
    U2 -. blocked .-> E4

    style E2 fill:#ffd966,stroke:#b58900
```

### 1.4 OIDC vs OAuth 2.0

- **OAuth 2.0** = protocol for getting an **access token** to call an API on behalf of a user.
- **OpenID Connect (OIDC)** = a thin layer on top of OAuth 2.0 that also issues an **ID token** answering "who is this user?"

You will use **both**:
- OIDC → sign the user into the web app.
- OAuth 2.0 → get an access token to call your own backend API (and optionally Microsoft Graph).

```mermaid
flowchart LR
    A["OAuth 2.0<br/>(authorization)"] -->|"gives you"| AT["Access Token<br/>'caller is allowed to do X<br/>on this API'"]
    B["OpenID Connect<br/>(authentication, built on OAuth 2.0)"] -->|"gives you"| IT["ID Token<br/>'this is who the user is'"]
    B -->|"also gives you"| AT

    style A fill:#fff2cc,stroke:#b58900
    style B fill:#d4f4dd,stroke:#28a745
```

---

## 2. Tokens — what's actually in them

After sign-in, your app receives JWTs. The claims that matter for multi-tenant:

| Claim | Meaning | Why it matters |
|---|---|---|
| `tid` | Tenant ID | **This is the customer org.** Key your DB off this. |
| `oid` | Object ID of the user inside the tenant | Stable per-user-per-tenant ID. Use as your user primary key. |
| `sub` | Subject — pairwise per app/user | Also stable; alternative to `oid`. |
| `preferred_username` | Email-like display name | Display only — **not** an identifier. Can change. |
| `name` | Display name | Display only. |
| `roles` | App roles assigned to this user | Your in-app authorization. |
| `scp` | Scopes the access token was issued for | E.g. `access_as_user`. |
| `iss` | Issuer | Must validate: `https://login.microsoftonline.com/{tid}/v2.0`. |
| `aud` | Audience | Must equal your API's client ID or `api://{client-id}`. |
| `exp`, `nbf`, `iat` | Expiry / not-before / issued-at | Lifetime validation. |

> **Golden rule:** the identity of a user is the composite **(`tid`, `oid`)**. Never trust email as an identifier.

### 2.1 ID token vs Access token

| | ID token | Access token |
|---|---|---|
| Purpose | Prove who the user is to the **client app** | Authorize a call to an **API** |
| Audience (`aud`) | The client app | The API |
| Validated by | The client app | The API |
| Format | Always JWT | JWT (for Entra-issued tokens) |

```mermaid
flowchart LR
    Entra["Entra ID"] -->|"issues"| IT["ID Token<br/>aud = WebApp"]
    Entra -->|"issues"| AT["Access Token<br/>aud = API<br/>scp = access_as_user"]

    IT -->|"validated by"| Web["Your Web App<br/>(the client)"]
    AT -->|"sent in<br/>Authorization: Bearer"| API["Your API"]
    API -->|"validates"| AT

    Web -."never sends ID token<br/>to the API".- API

    style IT fill:#cfe8ff,stroke:#0366d6
    style AT fill:#ffd966,stroke:#b58900
```

In ASP.NET Core, `Microsoft.Identity.Web` validates these for you — but you must configure issuer / audience correctly, and you should **add your own `tid` allow-list check**.

---

## 3. Scopes vs App Roles (delegated vs application permissions)

Two orthogonal axes of authorization:

### 3.1 Scopes (delegated permissions)
- Appear in the `scp` claim of an **access token**.
- Represent **what a user delegated** to the app while they are signed in.
- You **define** them on your API's app registration (e.g. `access_as_user`).
- You **request** them from the client (e.g. `api://{client-id}/access_as_user`).

### 3.2 App Roles
Defined on the app registration; appear in the `roles` claim. Two flavors:

| Assigned to | Token type | Use |
|---|---|---|
| **Users / groups** | ID + access tokens | Role-based auth inside your app (`OrgAdmin`, `Member`) |
| **Other apps** | Access token (no user) | Daemon / service-to-service calls |

> For your SaaS: define **one scope** `access_as_user` for user sign-in, plus **app roles** `OrgAdmin` / `Member` for in-app authorization.

```mermaid
flowchart TB
    subgraph Token["Access Token claims"]
        SCP["scp: 'access_as_user'"]
        ROLES["roles: ['OrgAdmin']"]
    end

    SCP -->|"answers"| Q1["What did the USER allow<br/>the app to do?<br/>(delegated permission)"]
    ROLES -->|"answers"| Q2["What is THIS USER<br/>allowed to do in the app?<br/>(in-app role)"]

    Q1 -->|"checked at"| GATE1["API entry:<br/>'is the scope present?'"]
    Q2 -->|"checked at"| GATE2["Inside business logic:<br/>[Authorize(Roles=\"OrgAdmin\")]"]

    style SCP fill:#cfe8ff,stroke:#0366d6
    style ROLES fill:#ffd966,stroke:#b58900
```

---

## 4. Consent: user consent vs admin consent

| Type | Who clicks | Scope of effect | When to use |
|---|---|---|---|
| **User consent** | Each user, first time | That user only | Low-risk personal scopes |
| **Admin consent** | A tenant admin, once | The whole tenant | B2B SaaS onboarding (your pattern) |

### 4.1 The admin-consent URL (this is your onboarding link)
```
https://login.microsoftonline.com/{tenant}/adminconsent
  ?client_id={your-client-id}
  &redirect_uri={your-onboarding-callback}
  &state={csrf-token}
```
- `{tenant}` can be `organizations`, `common`, a tenant ID, or a verified domain.
- After the admin approves, Entra creates the SP in their tenant and redirects to your callback with `tenant={their-tid}` and `admin_consent=True`.
- Your callback creates an `Org` row in your DB keyed by that `tid`. **Onboarding done.**

```mermaid
flowchart TB
    Start(["User clicks 'Sign in'"]) --> Q1{"Has THIS USER<br/>consented before?"}
    Q1 -- Yes --> In(["Signed in"])
    Q1 -- No --> Q2{"Does the app need<br/>admin-only permissions?"}
    Q2 -- No --> UC["User Consent prompt<br/>(this user only)"]
    UC --> In
    Q2 -- Yes --> AC["Admin Consent prompt<br/>(whole tenant, admin only)"]
    AC --> SP["Service Principal created<br/>in customer tenant"]
    SP --> In

    style AC fill:#ffd966,stroke:#b58900
    style UC fill:#cfe8ff,stroke:#0366d6
    style SP fill:#d4f4dd,stroke:#28a745
```

> Your SaaS uses the **admin consent** path so the whole org is onboarded in one click and all users from that org can then sign in without their own consent prompt.

---

## 5. End-to-end flow (mental model)

```mermaid
sequenceDiagram
    autonumber
    participant Admin as Customer Admin
    participant Browser
    participant App as Your Web App
    participant API as Your API
    participant Entra as Microsoft Entra ID
    participant DB as Your DB

    rect rgba(180,220,255,0.25)
    Note over Admin,DB: ONBOARDING — once per customer org
    Admin->>Browser: Click "Connect your org"
    Browser->>Entra: GET /{tenant}/adminconsent?client_id=...
    Entra->>Admin: Show requested permissions
    Admin->>Entra: Approve
    Entra->>Entra: Create Service Principal for your app in customer tenant
    Entra->>App: Redirect to /onboarding/callback?tenant={customerTid}&admin_consent=True
    App->>DB: INSERT Org(tid=customerTid, name=..., status=Active)
    end

    rect rgba(200,255,200,0.25)
    Note over Admin,DB: NORMAL USER SIGN-IN — every user
    Browser->>App: GET /
    App->>Entra: 302 to /organizations/oauth2/v2.0/authorize?scope=openid+profile+api://.../access_as_user
    Entra->>Browser: Login page
    Browser->>Entra: Credentials (+ MFA)
    Entra->>App: 302 to /signin-oidc?code=...
    App->>Entra: POST /token (exchange code -> ID token + access token)
    App->>App: Validate JWT (sig, iss, aud, exp, tid ∈ known Orgs)
    App->>DB: Upsert User(tid, oid); resolve Org by tid
    App->>Browser: Authenticated session, scoped to that Org
    end

    rect rgba(255,230,200,0.25)
    Note over Admin,DB: CALLING YOUR OWN API
    Browser->>App: Action that needs API call
    App->>API: GET /api/data  (Authorization: Bearer {accessToken})
    API->>API: Validate JWT; read tid + oid + roles
    API->>DB: SELECT * FROM ... WHERE OrgId = (tid)
    API->>App: Data scoped to org
    end
```

---

## 6. The two design decisions that protect you

### 6.1 Issuer / tenant allow-list
By default, sign-in via `/organizations` accepts users from **any** Entra tenant in the world. That is almost never what you want.

> **You must reject tenants that haven't onboarded.** In ASP.NET Core, hook `TokenValidationParameters.IssuerValidator` (or the `OnTokenValidated` event) and verify `tid` exists in your `Orgs` table — otherwise throw and return 401.

This is the single most important security control in a multi-tenant app.

### 6.2 Per-tenant data isolation
Every tenant-scoped table gets an `OrgId` foreign key. Every query is filtered by the `tid` from the current token. In EF Core: implement **global query filters** so isolation is enforced even if a developer forgets the `WHERE`.

```csharp
modelBuilder.Entity<Document>()
    .HasQueryFilter(d => d.OrgId == _currentOrgIdAccessor.OrgId);
```

---

## 7. Glossary cheat-sheet

| Term | One-liner |
|---|---|
| Tenant | One company's directory in Entra ID. |
| Tenant ID (`tid`) | GUID identifying that directory. |
| Publisher tenant | Your tenant — where the app registration lives. |
| App Registration | Definition of your app (client ID, secrets, scopes, roles). |
| Service Principal | Instance of your app in a tenant. Created on consent. |
| Client ID | Public identifier of your app registration. |
| Client secret / certificate | App's credential for confidential flows. |
| Redirect URI | Where Entra sends the auth code after sign-in. |
| Scope | Permission a user delegates to the app (`scp` claim). |
| App role | Role assigned to user or app (`roles` claim). |
| ID token | "Who is the user?" — for the client. |
| Access token | "What can this caller do on this API?" — for the API. |
| OIDC | Sign-in protocol on top of OAuth 2.0. |
| OAuth 2.0 | Protocol for getting access tokens. |
| Admin consent | Tenant admin approves the app for the whole tenant. |
| `/organizations` endpoint | Multi-tenant sign-in endpoint. |

---

## 8. What you should be able to answer before Step 2

If any of these are fuzzy, ask and we'll dig in:

1. Why do you only register the app once even though many companies will use it?
2. What concretely happens in the customer's tenant when their admin consents?
3. Why is `(tid, oid)` the right user identity, not email?
4. What is the difference between the `scp` claim and the `roles` claim?
5. Why is `/organizations` not enough on its own for security — what must you add?
6. Which token does the **web app** validate, and which token does the **API** validate?

---

## 9. Next step

**Step 2 — Design the tenancy model**: concrete database schema (Orgs, Users, Memberships, Roles), how `tid`/`oid` map to your tables, isolation strategy (shared DB + `OrgId` vs DB-per-tenant), and the exact onboarding state machine.
