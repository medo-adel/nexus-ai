# User guide — NEXUS AI

## What is NEXUS AI?

An AI assistant for your company: it reads your documents, answers
questions from them, and carries out tasks (research, analysis,
report writing) through specialised agents. Everything runs locally
on your company's machine — your documents never leave it.

## 1. First time: account and organisation

1. Open the app and register a new organisation: organisation name,
   your email, your name, a password.
2. You are now the **Owner** — you can invite colleagues later from
   the Users page.
3. Sign in. If you forget your password, use "Forgot password" and
   you will receive an email to reset it.

## 2. Upload a document (Knowledge)

1. From the **Knowledge** page, click "Upload document" and choose a
   file (PDF, Word, or text).
2. Wait until its status becomes **Indexed**. That means the system
   read it and split it into searchable chunks.
3. If the status is **Failed**, open the document to see the reason —
   usually an unsupported format or a corrupt file. Fix it and
   upload again.

## 3. Ask a question about your documents

1. From the **Knowledge** page, type your question in Arabic or
   English, for example: "How many days is the annual leave?"
2. The system answers **from the documents only**, and shows the
   source of each answer (document name and chunk).
3. If the answer is not in the documents, it says so plainly:
   "The documents do not contain information that answers this
   question" — it never invents an answer.
4. Always check the shown source before relying on the answer.

## 4. Run a task with the agents

1. From the **Executions** page, click "New execution" and write the
   task, for example: "Summarise the quarterly report".
2. The **Supervisor** plans the task and hands it to the agents:
   research, analysis, review, documentation.
3. Follow the steps live on the execution detail page: each step
   shows its summary and the tokens it used.
4. You can pause or cancel an execution. If it fails, you can retry
   from the last checkpoint (it does not start from zero).

## 5. Approvals — when an execution waits for you

Some sensitive actions (such as sending an email) pause and ask for
a human approval:

1. You will find the request on the **Approvals** page with full
   context: what the action is, why, and the proposed text.
2. You have three options:
   - **Approve**: the action runs immediately.
   - **Reject**: the execution stops and the action does not run.
   - **Request modification**: write your note, and the agent tries
     once more following it.
3. **An approval expires after 24 hours.** If it expires, that is
   recorded and the approval must be requested again.
4. Financial actions and deletions need **two approvals from two
   different people** — one approval is not enough.
5. Every decision is recorded: the approval detail page shows the
   full decision history.

## 6. Monitoring

The **Monitoring** page shows: service health, this month's
execution and token counts, pending approvals, and the audit log
(who did what, and when). If the page does not appear for you, your
role does not allow it — ask the Owner for the Viewer role.

## 7. Frequently asked questions

- **Can the system see another organisation's documents?** No.
  Every organisation is fully isolated from the others.
- **Can agents send email without my knowledge?** No — email always
  needs your approval before it sends.
- **What if the system gives a wrong answer?** Check the shown
  source. If the source is right and the answer is wrong, tell the
  administrator — your note will be used to improve the system.
- **Are my conversations kept?** Yes, as conversation memory, and
  they are deleted automatically 90 days after last use.
- **I was signed out — do I get my session back?** Sign in again —
  a session lasts 15 minutes and refreshes automatically while you
  use the app.
