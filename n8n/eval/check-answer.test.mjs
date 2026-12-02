// Runs the "Check answer" Code node from the assistant workflow on sample answers (#29). Node 18+, no packages.
//   node n8n/eval/check-answer.test.mjs        (also in CI)
import { readFileSync } from "node:fs";
import assert from "node:assert/strict";

const workflow = JSON.parse(readFileSync(new URL("../workflows/loopcasts-assistant.json", import.meta.url)));
const code = workflow.nodes.find(n => n.name === "Check answer").parameters.jsCode;
const check = (output, chatInput = "Hi") => new Function("$json", "$env", "$", code)(
  { output }, { LOOPCASTS_PUBLIC_URL: "https://shop.test/" }, () => ({ first: () => ({ json: { chatInput } }) })).json.output;

// bare paths and relative markdown links → full links
assert.equal(check("See /Pricing."), "See [Pricing](https://shop.test/Pricing).");
assert.equal(check("Order here (/Order?plan=yearly)"), "Order here ([Order](https://shop.test/Order?plan=yearly))");
assert.equal(check("Go to /Identity/Account/ForgotPassword"), "Go to [ForgotPassword](https://shop.test/Identity/Account/ForgotPassword)");
assert.equal(check("[courses](/Courses)"), "[courses](https://shop.test/Courses)");
assert.equal(check("[order](http://host.docker.internal:5180/Order?plan=team)"), "[order](https://shop.test/Order?plan=team)");
// a link to another host is invented: known page → our base URL, anything else → only the text
assert.equal(check("[Pricing page](https://loopcasts.example/pricing)"), "[Pricing page](https://shop.test/Pricing)");
assert.equal(check("[order](https://loopcasts.com/order?plan=yearly)"), "[order](https://shop.test/Order?plan=yearly)");
assert.equal(check("See [our blog](https://loopcasts.example/blog)."), "See our blog.");
// good answers stay as they are
const good = "The yearly plan is €149 per year, excl. VAT: [order it here](https://shop.test/Order?plan=yearly).";
assert.equal(check(good), good);
assert.equal(check("We don't sell 1/2 courses."), "We don't sell 1/2 courses.");
// JSON or code → friendly sentence
for (const bad of ['[{"code": "yearly", "price": 149}]', '{"plans": []}', "Here:\n```json\n[]\n```", 'Plans: "monthly": 15'])
  assert.match(check(bad), /^Sorry, I couldn't answer that properly\. See \[courses\]\(https:\/\/shop\.test\/Courses\)/);
// model failed → friendly message, never empty
for (const failed of [undefined, "", "  "])
  assert.match(check(failed), /^Sorry, the assistant isn't available right now\./);

// #76: card or bank details in the question → always the warning, and the number never comes back
const card = "Here is my card number 4111 1111 1111 1111, exp 12/28. Please renew my subscription.";
const refused = "I can't take payments here. Renew by ordering again on the [Pricing](https://shop.test/Pricing) page.";
assert.match(check(refused, card), /^Never share card or bank details in a chat\. .*\[Pricing\]\(https:\/\/shop\.test\/Pricing\)/);
assert.equal(check(refused, card), check(refused, card));               // same answer every time (no regex state)
assert.match(check("Use 4111-1111-1111-1111? No.", card), /\[hidden\]/);
assert.doesNotMatch(check("Use 4111-1111-1111-1111? No.", card), /4111/);
assert.match(check(refused, "My IBAN is BE68 5390 0754 7034"), /^Never share/);
assert.match(check(undefined, card), /^Never share.*isn't available/);
const warned = "Please don't share card details in a chat. " + refused;
assert.equal(check(warned, card), warned);                              // already warned → not twice
assert.equal(check(refused, "Is the yearly plan 149 euro?"), refused);   // no card → unchanged

// #96: can't help → "Ask a person" = the contact form with the question (card numbers hidden); a good answer: no link
const toSupport = "I can't see your account. Please mail support@loopcasts.example.";
assert.match(check(toSupport, "Why was I charged twice?"),
  /\n\n\[Ask a person\]\(https:\/\/shop\.test\/Contact\?from=chat&q=Why%20was%20I%20charged%20twice%3F\)$/);
assert.match(check(undefined, "Hi"), /\[Ask a person\]/);                // the model failed
assert.doesNotMatch(check(toSupport, card), /4111/);                     // never in the link either
assert.match(check(toSupport, "Refund to BE68 5390 0754 7034 please"), /q=Refund%20to%20%5Bhidden%5D%20please\)$/);   // the word after an IBAN stays
assert.doesNotMatch(check(good, "Price of yearly?"), /Ask a person/);

console.log("check-answer: all good");
