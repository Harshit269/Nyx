// Nyx: open on phone. Right-click a link (or the page) and pick "Open on phone", or click the
// toolbar button. The address goes to the Nyx app on this laptop through the browser's native
// messaging (only this extension may talk to it), and Nyx sends it to your phone over its
// encrypted link. Nothing goes to the internet.
const HOST = "com.amak.nyx";

chrome.runtime.onInstalled.addListener(() => {
  chrome.contextMenus.removeAll(() => {
    chrome.contextMenus.create({ id: "link", title: "Open link on phone (Nyx)", contexts: ["link"] });
    chrome.contextMenus.create({ id: "page", title: "Open this page on phone (Nyx)", contexts: ["page"] });
  });
});

chrome.contextMenus.onClicked.addListener((info, tab) => {
  send(info.menuItemId === "link" ? info.linkUrl : info.pageUrl, tab && tab.id);
});

chrome.action.onClicked.addListener(tab => send(tab.url, tab.id));

function send(url, tabId) {
  if (!/^https?:\/\//i.test(url || "")) {
    show(tabId, false, "Only web pages (http or https) can be opened on the phone.");
    return;
  }
  chrome.runtime.sendNativeMessage(HOST, { t: "open_url", url }, reply => {
    if (chrome.runtime.lastError) {
      show(tabId, false, "Can't reach Nyx. Open Nyx on this laptop, then Settings > Sharing > Open on phone, in your browser > Add.");
    } else {
      show(tabId, !!(reply && reply.ok), (reply && reply.msg) || "");
    }
  });
}

function show(tabId, ok, msg) {
  const where = tabId === undefined ? {} : { tabId };
  chrome.action.setBadgeBackgroundColor({ ...where, color: ok ? "#1f883d" : "#d1242f" });
  chrome.action.setBadgeText({ ...where, text: ok ? "✓" : "!" });
  chrome.action.setTitle({ ...where, title: ok ? "Sent to your phone" : msg || "Couldn't send it" });
  setTimeout(() => {
    chrome.action.setBadgeText({ ...where, text: "" });
    chrome.action.setTitle({ ...where, title: "Open this page on your phone" });
  }, ok ? 2500 : 6000);
}
