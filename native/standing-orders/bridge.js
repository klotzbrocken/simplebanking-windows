import { createInterface } from "node:readline";
import { Confirmation, Dialog, DialogContext, Field, Redirect, RedirectHandle, Result, RoutexClient, SecrecyLevel, Selection } from "routex-client";

const client = new RoutexClient(process.argv.includes("--integration") ? new URL("https://integration.yaxi.tech") : undefined);
const bytes = value => value == null ? undefined : Array.from(value);

function response(value) {
    if (value instanceof Result)
        return { kind: "result", jwt: value.jwt, connectionData: bytes(value.connectionData) };
    if (value instanceof Redirect)
        return { kind: "redirect", url: value.url.href, context: bytes(value.context) };
    if (value instanceof RedirectHandle)
        return { kind: "redirectHandle", handle: value.handle, context: bytes(value.context) };
    if (!(value instanceof Dialog)) throw new Error("Unknown response");
    const input = value.input;
    const context = bytes(input.context);
    let control;
    if (input instanceof Confirmation)
        control = { kind: "confirmation", context };
    else if (input instanceof Selection)
        control = { kind: "selection", context, options: input.options };
    else if (input instanceof Field)
        control = { kind: "field", context, secrecy: input.secrecyLevel === SecrecyLevel.Plain ? 0 : 1,
            minLength: input.minLength, maxLength: input.maxLength };
    else throw new Error("Unknown dialog");
    return { kind: "dialog", dialogContext: value.context === DialogContext.Sca ? 0 : null,
        message: value.message, input: control,
        image: value.image && { mimeType: value.image.mimeType, data: bytes(value.image.data) } };
}

async function call(request) {
    const { op, ticket } = request;
    switch (op) {
        case "version":
            return { kind: "version", service: "StandingOrders" };
        case "standingOrders": {
            const credentials = { ...request.credentials };
            if (credentials.connectionData) credentials.connectionData = Uint8Array.from(credentials.connectionData);
            return response(await client.standingOrders({ ticket, credentials }));
        }
        case "confirm":
            return response(await client.confirmStandingOrders({ ticket, context: Uint8Array.from(request.context) }));
        case "respond":
            return response(await client.respondStandingOrders({ ticket, context: Uint8Array.from(request.context), response: request.input }));
        case "registerRedirect": {
            const url = await client.registerRedirectUri({ ticket, handle: request.handle, redirectUri: new URL(request.redirectUri) });
            return { kind: "url", url: String(url) };
        }
        default:
            throw new Error("Unknown operation");
    }
}

for await (const line of createInterface({ input: process.stdin, crlfDelay: Infinity })) {
    let result;
    try {
        result = await call(JSON.parse(line));
    } catch (error) {
        const type = error?.name?.replace(/Exception$/, "") ?? "BridgeError";
        const code = { MISSING_SETUP: 0, ACTION_REQUIRED: 1 }[error?.code];
        result = { kind: "error", type, code,
            userMessage: typeof error?.userMessage === "string" ? error.userMessage : undefined,
            message: "Der Dauerauftragsabruf konnte nicht abgeschlossen werden." };
    }
    process.stdout.write(JSON.stringify(result) + "\n");
}
