// Dedicated Apps Script project owned by the authorized Olympus mail account.
// Set EMAIL_RELAY_SECRET in Script properties. Never hardcode the secret.
function doPost(e) {
  try {
    if (!e || !e.postData || typeof e.postData.contents !== 'string' ||
        e.postData.contents.length > 160000) return reply_(false);
    const req = JSON.parse(e.postData.contents);
    if (!req || typeof req.timestamp !== 'string' || !/^\d{10}$/.test(req.timestamp) ||
        typeof req.nonce !== 'string' || !/^[a-f0-9]{32}$/.test(req.nonce) ||
        typeof req.payload !== 'string' || req.payload.length > 150000 ||
        !/^[A-Za-z0-9+/]+={0,2}$/.test(req.payload) ||
        typeof req.signature !== 'string' || !/^[a-f0-9]{64}$/.test(req.signature))
      return reply_(false);

    const now = Math.floor(Date.now() / 1000);
    if (Math.abs(now - Number(req.timestamp)) > 120) return reply_(false);
    const props = PropertiesService.getScriptProperties();
    const secret = props.getProperty('EMAIL_RELAY_SECRET');
    if (!secret || !/^[a-fA-F0-9]{64}$/.test(secret)) return reply_(false);
    const canonical = req.timestamp + '.' + req.nonce + '.' + req.payload;
    const mac = Utilities.computeHmacSha256Signature(canonical, secret, Utilities.Charset.UTF_8)
      .map(b => ('0' + ((b + 256) % 256).toString(16)).slice(-2)).join('');
    if (!sameMac_(mac, req.signature)) return reply_(false);

    const message = JSON.parse(Utilities.newBlob(Utilities.base64Decode(req.payload)).getDataAsString('UTF-8'));
    if (!message || typeof message.to !== 'string' || message.to.length > 254 ||
        !/^[^\s@,;<>]+@[^\s@,;<>]+\.[^\s@,;<>]+$/.test(message.to) ||
        typeof message.subject !== 'string' || !message.subject.trim() ||
        message.subject.length > 200 || /[\r\n]/.test(message.subject) ||
        typeof message.body !== 'string' || !message.body || message.body.length > 16000)
      return reply_(false);

    const lock = LockService.getScriptLock();
    if (!lock.tryLock(5000)) return reply_(false);
    try {
      // Durable nonce store. Reserve before sending, including failed attempts.
      const current = Math.floor(Date.now() / 1000);
      if (Math.abs(current - Number(req.timestamp)) > 120) return reply_(false);
      const entries = JSON.parse(props.getProperty('EMAIL_RELAY_RECENT') || '[]')
        .filter(entry => entry.at > current - 300);
      if (entries.some(entry => entry.nonce === req.nonce) ||
          entries.length >= 30 || MailApp.getRemainingDailyQuota() < 1)
        return reply_(false);
      entries.push({nonce: req.nonce, at: current});
      props.setProperty('EMAIL_RELAY_RECENT', JSON.stringify(entries));
      MailApp.sendEmail({to: message.to, subject: message.subject, body: message.body, name: 'Team Olympus'});
      return reply_(true);
    } finally {
      lock.releaseLock();
    }
  } catch (_) {
    // Never log OTPs, recipients, request bodies or credentials.
    return reply_(false);
  }
}

function sameMac_(left, right) {
  if (left.length !== right.length) return false;
  let diff = 0;
  for (let i = 0; i < left.length; i++) diff |= left.charCodeAt(i) ^ right.charCodeAt(i);
  return diff === 0;
}

function reply_(ok) {
  return ContentService.createTextOutput(JSON.stringify({ok: ok}))
    .setMimeType(ContentService.MimeType.JSON);
}

// Run once in the editor to grant MailApp permission. Does not send mail.
function authorizeMail() {
  MailApp.getRemainingDailyQuota();
}
