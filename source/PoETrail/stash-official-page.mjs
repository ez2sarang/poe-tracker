// Runs on the Kakao PoE website. Only interact with visible account controls
// and rendered item tooltips. No game or website API requests originate here.
export function officialPage(action, expected = {}) {
  if (location.origin !== 'https://poe.kakaogames.com') return null;
  const visible = (element) => Boolean(element?.getClientRects().length);
  const clean = (value) => (value ?? '').replace(/\s+/gu, ' ').trim();
  const text = (element) => clean(element?.textContent);
  const header = document.querySelector('#inventory-controls');
  const accountLink = [...document.querySelectorAll('a[href*="/account/view-profile/"]')].find((link) =>
    visible(link) && /^.+#\d{4}$/u.test(text(link)));
  const account = accountLink?.pathname;
  const signedIn = Boolean(account) && visible(header?.querySelector('.icon'));
  if (action === 'login-status') return {
    signedIn, accountPage:/^\/my-account\/?$/u.test(location.pathname), visiblePage:document.visibilityState === 'visible',
    needsLogin:!signedIn && (/^\/login\/?$/u.test(location.pathname)
      || [...document.querySelectorAll('a[href]')].some((link) => link.origin === location.origin
        && /^\/login\/?$/u.test(link.pathname) && text(link) === '로그인' && visible(link))),
  };
  const manager = document.querySelector('#inventory-manager');
  const stash = manager?.querySelector('.stashPanel');
  const selector = '.tabWindow .tabs > .tab';
  const tabs = [...(stash?.querySelectorAll(selector) ?? [])];
  const label = (tab) => text(tab?.querySelector('.label'));
  const selected = tabs.findIndex((tab) => tab.querySelector('.label')?.style.backgroundPosition === '0px 26px');
  const area = stash?.querySelector('.stashTabContainer > .stashTabContents');
  const character = manager?.querySelector('.characters .character.active');
  const characterName = text(character?.querySelector('.characterName'));
  const league = character?.innerText.split('\n').at(-1)?.trim().replace(/\s*리그$/u, '');
  const loader = stash?.querySelector('.stashTabContainer > .loading');
  const loading = visible(loader);
  const active = action === 'status' || action === 'open' || action === 'stash';
  if (!active && (account !== expected.account || league !== expected.league || characterName !== expected.character)) return null;
  const items = () => [...(area?.querySelectorAll('.newItemContainer.itemRendered.itemPlaced') ?? [])].filter(visible);

  if (action === 'status') {
    const choices = [...(stash?.querySelectorAll('.stashTabSelectWrapper .option') ?? [])];
    const tabTypes = choices.length === tabs.length && choices.every((option, i) => text(option) === label(tabs[i]))
      ? choices.map((option) => [...option.classList].find((name) => /(?:Stash|Folder)$/u.test(name))) : [];
    const stashButton = manager?.querySelector('.showStashButton');
    return { signedIn, manager:visible(manager),
      stash:visible(stash), account, accountLabel:text(accountLink), league, character:characterName,
      stashButton:visible(stashButton) && !stashButton.disabled && stashButton.getAttribute('aria-disabled') !== 'true',
      tabs:tabs.map(label), tabTypes };
  }
  if (action === 'open') {
    [...document.querySelectorAll('.kg-modal--show .modal__button-close')].find(visible)?.click();
    const button = header?.querySelector('.icon');
    if (!visible(manager) && visible(button)) button.click();
    return true;
  }
  if (action === 'stash') {
    const button = manager?.querySelector('.showStashButton');
    if (visible(stash) && (tabs.length || loading)) return true;
    if (!visible(button) || button.disabled || button.getAttribute('aria-disabled') === 'true') return false;
    button.click();
    return true;
  }
  if (action === 'select') {
    const button = tabs[expected.index]?.querySelector('.label');
    if (!button || text(button) !== expected.name) return false;
    // The site's own tab selector reveals the same label and follows the same
    // click handler for tabs that overflow the strip.
    const before = items();
    window.__poeTrackerRead?.observer?.disconnect();
    const marker = { index:expected.index, before:selected === expected.index ? [] : before, loadingSeen:loading };
    window.__poeTrackerRead = marker;
    if (loader && selected !== expected.index) {
      marker.observer = new MutationObserver(() => { marker.loadingSeen ||= visible(loader); });
      marker.observer.observe(loader, { attributes:true });
    }
    if (selected !== expected.index) button.click();
    marker.loadingSeen ||= visible(loader);
    return true;
  }
  if (selected !== expected.index || label(tabs[selected]) !== expected.name || !visible(area) || loading) return null;
  const kind = [...area.classList].find((name) => name !== 'stashTabContents') ?? 'grid';
  const marker = window.__poeTrackerRead;
  const nodes = items();
  if (marker?.index !== expected.index || nodes.some((node) => marker.before.includes(node))) return null;
  const pending = area.querySelectorAll('.newItemContainer.itemPlaced:not(.itemRendered)').length;
  if (marker.approved && (marker.approved.length !== nodes.length
      || marker.approved.some((node, index) => nodes[index] !== node))) return null;
  if (action === 'current') {
    if (pending || (!nodes.length && !marker.loadingSeen)) return null;
    marker.approved ??= nodes;
    marker.observer?.disconnect();
    return { kind, count:nodes.length };
  }
  if (action !== 'items' || pending || !marker.approved) return null;
  const grid = kind === 'grid' ? 12 : kind === 'quadStash' ? 24 : 0;
  const cell = grid ? area.clientWidth / grid : 0;
  const popupSelector = '.itemPopupContainer';
  const visiblePopups = () => [...document.querySelectorAll(popupSelector)].filter(visible);
  const lines = (node) => (node?.innerText ?? '').split('\n').map(clean).filter(Boolean);
  const modLabels = { implicitMod:'고정 속성', explicitMod:'명시 속성', enchantMod:'인챈트',
    fracturedMod:'분열 속성', craftedMod:'제작 속성', scourgeMod:'타락 속성' };
  const rarities = { normalPopup:'일반', magicPopup:'마법', rarePopup:'희귀', uniquePopup:'고유',
    gemPopup:'젬', currencyPopup:'화폐', divinationCardPopup:'점술 카드', questPopup:'퀘스트',
    relicPopup:'유물', foilUniquePopup:'고유' };

  return nodes.slice(expected.offset, expected.offset + 30).map((node) => {
    const icon = node.querySelector('.iconContainer .icon');
    if (!icon) return null;
    const prior = new Set(visiblePopups());
    const rect = icon.getBoundingClientRect();
    const mouse = { bubbles:true, clientX:rect.left + rect.width / 2, clientY:rect.top + rect.height / 2,
      relatedTarget:document.body };
    icon.dispatchEvent(new MouseEvent('mouseover', mouse));
    try {
      const popup = visiblePopups().find((candidate) => !prior.has(candidate));
      const header = popup?.querySelector('.itemHeader');
      const typeLine = text(header?.querySelector('.itemName.typeLine'));
      const name = text(header?.querySelector('.itemName:not(.typeLine)')) || typeLine;
      if (!name) return null;
      const details = [];
      let section;
      const content = popup.querySelector('.itemBoxContent > .content');
      for (const line of content?.children ?? []) {
        const mod = Object.keys(modLabels).find((className) => line.classList.contains(className));
        if (mod && section !== mod) details.push(modLabels[mod]);
        if (mod) section = mod;
        if (line.matches('.descrText, .flavourText, .separator, .itemLevelHelp, .itemNote')) continue;
        for (const value of lines(line)) {
          const stack = /^중첩 개수:\s*([\d,]+)\//u.exec(value);
          details.push(stack ? '수량: ' + stack[1].replaceAll(',', '') : value);
        }
      }
      const size = /(?:^|\s)iW(\d+) iH(\d+)(?:\s|$)/u.exec(node.className);
      const left = parseFloat(node.style.left);
      const top = parseFloat(node.style.top);
      const coordinate = (px) => cell && Number.isFinite(px) && px >= 0 && px / cell < grid
        ? Math.round(px / cell) + 1 : undefined;
      const image = icon.querySelector('img');
      const imageUrl = image?.currentSrc || image?.src;
      const iconUrl = imageUrl && /^https:\/\/web\.poecdn\.com\//iu.test(imageUrl) ? imageUrl : undefined;
      return { name, base:typeLine || name, rarity:rarities[[...popup.classList].find((key) => key in rarities)], iconUrl,
        width:size ? Number(size[1]) : undefined, height:size ? Number(size[2]) : undefined,
        column:coordinate(left), row:coordinate(top), details:details.join('\n') };
    } finally {
      icon.dispatchEvent(new MouseEvent('mouseout', mouse));
    }
  });
}
