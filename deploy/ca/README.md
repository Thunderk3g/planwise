# Extra certificate authorities

Only needed for the optional Meetings and AI feature, and only if this server's network inspects HTTPS traffic (for example Cisco Umbrella, Zscaler or a company proxy). Such a network re-signs outside connections with the company's own certificate authority, which the Planwise containers do not know. The admin screen's **Test** button then says "The connection to the service is not trusted".

To fix it:

1. Ask your network team for the inspection service's root certificate, in PEM form (a text file that starts with `-----BEGIN CERTIFICATE-----`).
2. Put it in this folder with the ending `.crt` or `.pem`.
3. Run `docker compose restart api worker`.

Files here are trusted in addition to the usual public authorities, and only for the calls Planwise makes to the speech-to-text and AI services. They are not committed to git. Add only certificates you got from your own network team.
