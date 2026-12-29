import { HubConnectionBuilder, LogLevel } from '@microsoft/signalr';

const API_BASE = (import.meta.env.VITE_API_BASE ?? 'http://localhost:5000').replace(/\/+$/, '');
const PAGE_SIZE = 20;
const POLL_INTERVAL = 300;
const CHANNELS = ['push', 'email', 'sms', 'whatsapp'];
const LABELS = { push: 'Push', email: 'Email', sms: 'SMS', whatsapp: 'WhatsApp' };
const ADDRESS_LABELS = { email: 'Email', sms: 'SMS', whatsapp: 'WhatsApp' };

const $ = (id) => document.getElementById(id);
const elements = {
  connectionStatus: $('connectionStatus'),
  connectionLabel: $('connectionLabel'),
  connectionNotice: $('connectionNotice'),
  deliveryAnnouncement: $('deliveryAnnouncement'),
  userIdDisplay: $('userIdDisplay'),
  newSessionBtn: $('newSessionBtn'),
  unreadCount: $('unreadCount'),
  composerForm: $('composerForm'),
  inputTitle: $('inputTitle'),
  inputBody: $('inputBody'),
  recipientFields: $('recipientFields'),
  scenarioSelect: $('scenarioSelect'),
  scenarioNote: $('scenarioNote'),
  formError: $('formError'),
  sendBtn: $('sendBtn'),
  deliverySummary: $('deliverySummary'),
  aggregateStatus: $('aggregateStatus'),
  deliveryContent: $('deliveryContent'),
  deliveryEmpty: $('deliveryEmpty'),
  inboxState: $('inboxState'),
  notificationList: $('notificationList'),
  toggleUnreadBtn: $('toggleUnreadBtn'),
  markAllReadBtn: $('markAllReadBtn'),
  activityLog: $('activityLog'),
};

const state = {
  userId: null,
  hub: null,
  hubStatus: 'connecting',
  apiAvailable: null,
  notifications: [],
  selectedId: null,
  selectedNotification: null,
  unreadCount: 0,
  unreadOnly: false,
  loadingInbox: true,
  inboxError: '',
  inboxLoadVersion: 0,
  sending: false,
  recipientBases: {
    email: 'alex@example.test',
    sms: '+1 555 555 0101',
    whatsapp: '+1 555 555 0101',
  },
  observedAttempts: new Map(),
  deliverySnapshots: new Map(),
  pollTimer: null,
  pollBusy: false,
  hubRetryTimer: null,
};

function generateUUID() {
  return crypto.randomUUID
    ? crypto.randomUUID()
    : 'xxxxxxxx-xxxx-4xxx-yxxx-xxxxxxxxxxxx'.replace(/[xy]/g, (char) => {
        const random = Math.random() * 16 | 0;
        return (char === 'x' ? random : (random & 0x3 | 0x8)).toString(16);
      });
}

function loadOrCreateUserId() {
  let id = localStorage.getItem('notifhub_userId');
  if (!id) {
    id = generateUUID();
    localStorage.setItem('notifhub_userId', id);
  }
  return id;
}

function updateConnection() {
  const { connectionStatus, connectionLabel, connectionNotice } = elements;
  let label = 'Connecting';
  let visualState = 'connecting';

  if (state.apiAvailable === false) {
    label = 'API offline';
    visualState = 'offline';
  } else if (state.hubStatus === 'reconnecting' || state.hubStatus === 'offline') {
    label = state.hubStatus === 'reconnecting' ? 'SignalR reconnecting' : 'SignalR offline';
    visualState = state.hubStatus;
  } else if (state.apiAvailable === true && state.hubStatus === 'connected') {
    label = 'Live';
    visualState = 'connected';
  } else if (state.apiAvailable === true) {
    label = 'API connected';
    visualState = 'connected';
  }

  connectionLabel.textContent = label;
  connectionStatus.dataset.state = visualState;
  connectionNotice.hidden = false;

  if (state.apiAvailable === false) {
    connectionNotice.dataset.kind = 'offline';
    connectionNotice.textContent = `The notification API at ${API_BASE} is not responding. Start the API, then try again.`;
  } else if (state.hubStatus === 'reconnecting' || state.hubStatus === 'offline') {
    connectionNotice.dataset.kind = 'reconnecting';
    connectionNotice.textContent = 'The live connection is interrupted. The inbox will refresh when it reconnects; pending deliveries are checked over the API.';
  } else if (state.apiAvailable === null || state.hubStatus === 'connecting') {
    connectionNotice.dataset.kind = 'reconnecting';
    connectionNotice.textContent = 'Connecting to the notification service…';
  } else {
    connectionNotice.hidden = true;
    connectionNotice.textContent = '';
  }
}

function setApiAvailable(available) {
  state.apiAvailable = available;
  updateConnection();
}

function setHubStatus(status) {
  state.hubStatus = status;
  updateConnection();
}

function addActivity(message) {
  const item = document.createElement('li');
  const time = document.createElement('time');
  time.dateTime = new Date().toISOString();
  time.textContent = new Date().toLocaleTimeString([], { hour: '2-digit', minute: '2-digit', second: '2-digit' });
  item.append(time, document.createTextNode(message));
  elements.activityLog.prepend(item);
  while (elements.activityLog.children.length > 80) elements.activityLog.lastElementChild.remove();
}

function shortId(id) {
  return typeof id === 'string' ? id.slice(0, 8) : '';
}

function apiUrl(path) {
  return `${API_BASE}${path}`;
}

async function apiFetch(method, path, body) {
  const options = { method, headers: { 'Content-Type': 'application/json' } };
  if (body !== undefined) options.body = JSON.stringify(body);

  try {
    const response = await fetch(apiUrl(path), options);
    setApiAvailable(true);
    return response;
  } catch (error) {
    setApiAvailable(false);
    addActivity(`${method} ${path} failed: ${error.message}`);
    throw error;
  }
}

async function responseJson(response) {
  try {
    return await response.json();
  } catch {
    return null;
  }
}

function applyUserId(id) {
  state.userId = id;
  localStorage.setItem('notifhub_userId', id);
  elements.userIdDisplay.textContent = id;
  elements.userIdDisplay.title = id;
  renderRecipientFields();
}

function buildHub() {
  return new HubConnectionBuilder()
    .withUrl(apiUrl('/hubs/notifications'))
    .withAutomaticReconnect()
    .configureLogging(LogLevel.Warning)
    .build();
}

async function connectHub() {
  if (state.hubRetryTimer) {
    clearTimeout(state.hubRetryTimer);
    state.hubRetryTimer = null;
  }

  const hub = buildHub();
  state.hub = hub;

  hub.on('NewNotification', (notification) => {
    if (!notification || notification.recipientUserId !== state.userId) return;
    upsertNotification(notification);
    addActivity(`SignalR received notification ${shortId(notification.id)}.`);
    void syncUnreadCount();
  });

  hub.on('UnreadCountUpdated', (payload) => {
    if (Number.isFinite(payload?.count)) {
      state.unreadCount = payload.count;
      renderUnreadCount();
      renderInbox();
    }
  });

  hub.onreconnecting(() => {
    setHubStatus('reconnecting');
    addActivity('SignalR is reconnecting.');
  });

  hub.onreconnected(async () => {
    setHubStatus('connected');
    addActivity('SignalR reconnected; refreshing notifications.');
    try {
      await hub.invoke('JoinUserGroup', state.userId);
      await Promise.all([loadNotifications(), syncUnreadCount()]);
      if (state.selectedId) await refreshSelectedNotification(state.selectedId);
    } catch (error) {
      addActivity(`Refresh after reconnect failed: ${error.message}`);
    }
  });

  hub.onclose(() => {
    setHubStatus('offline');
    addActivity('SignalR connection closed.');
    scheduleHubRetry();
  });

  try {
    await hub.start();
    await hub.invoke('JoinUserGroup', state.userId);
    setHubStatus('connected');
    addActivity(`SignalR connected for recipient session ${shortId(state.userId)}.`);
  } catch (error) {
    setHubStatus('reconnecting');
    addActivity(`SignalR connection failed: ${error.message}`);
    scheduleHubRetry();
  }
}

function scheduleHubRetry() {
  if (state.hubRetryTimer) return;
  state.hubRetryTimer = window.setTimeout(() => {
    state.hubRetryTimer = null;
    void connectHub();
  }, 2500);
}

async function rejoinHub(newUserId) {
  const oldUserId = state.userId;
  if (state.hub?.state === 'Connected') {
    try {
      await state.hub.invoke('LeaveUserGroup', oldUserId);
    } catch (error) {
      addActivity(`Could not leave the previous SignalR group: ${error.message}`);
    }
  }

  applyUserId(newUserId);
  if (state.hub?.state === 'Connected') {
    await state.hub.invoke('JoinUserGroup', newUserId);
    addActivity(`Joined recipient session ${shortId(newUserId)}.`);
  }
}

function hasPush(notification) {
  return (notification?.deliveries ?? []).some((delivery) => delivery.channel === 'push');
}

function isUnreadPush(notification) {
  return hasPush(notification) && !notification.isRead;
}

function upsertNotification(notification) {
  if (!notification?.id) return;
  const existing = state.notifications.find((item) => item.id === notification.id);
  let next = notification;

  // A read state already confirmed by this session must not be undone by a late
  // POST response or a duplicate SignalR event.
  if (existing?.isRead && !notification.isRead && hasPush(notification)) {
    next = { ...notification, isRead: true, readAt: existing.readAt };
  }

  state.notifications = [
    next,
    ...state.notifications.filter((item) => item.id !== notification.id),
  ]
    .sort((a, b) => new Date(b.createdAt ?? 0) - new Date(a.createdAt ?? 0))
    .slice(0, PAGE_SIZE);

  if (state.selectedId === next.id) state.selectedNotification = next;
  renderInbox();
}

async function loadNotifications() {
  const requestVersion = ++state.inboxLoadVersion;
  const requestedUserId = state.userId;
  state.inboxError = '';
  renderInbox();
  try {
    const query = new URLSearchParams({
      userId: requestedUserId,
      page: '1',
      pageSize: String(PAGE_SIZE),
      unreadOnly: String(state.unreadOnly),
    });
    const response = await apiFetch('GET', `/notifications?${query}`);
    if (!response.ok) {
      const error = await responseJson(response);
      throw new Error(error?.title || `The API returned ${response.status}.`);
    }
    const data = await responseJson(response);
    if (requestVersion !== state.inboxLoadVersion || requestedUserId !== state.userId) return;
    state.notifications = (Array.isArray(data?.items) ? data.items : [])
      .sort((a, b) => new Date(b.createdAt ?? 0) - new Date(a.createdAt ?? 0));
    state.loadingInbox = false;
    addActivity(`Inbox loaded (${state.notifications.length} notifications).`);
    renderInbox();
  } catch (error) {
    if (requestVersion !== state.inboxLoadVersion || requestedUserId !== state.userId) return;
    state.loadingInbox = false;
    state.inboxError = `Can't load notifications: ${error.message}. Check that the API is running, then retry.`;
    renderInbox();
  }
}

async function syncUnreadCount() {
  const requestedUserId = state.userId;
  try {
    const query = new URLSearchParams({ userId: requestedUserId });
    const response = await apiFetch('GET', `/notifications/unread-count?${query}`);
    if (!response.ok) throw new Error(`The API returned ${response.status}.`);
    const result = await responseJson(response);
    if (requestedUserId === state.userId && Number.isFinite(result?.count)) {
      state.unreadCount = result.count;
      renderUnreadCount();
      renderInbox();
    }
  } catch (error) {
    addActivity(`Unread count could not be refreshed: ${error.message}`);
  }
}

function renderUnreadCount() {
  elements.unreadCount.textContent = `${state.unreadCount} unread`;
  elements.markAllReadBtn.disabled = state.unreadCount === 0;
}

function setFieldError(id, input, message) {
  const error = $(id);
  error.textContent = message;
  if (input) input.setAttribute('aria-invalid', message ? 'true' : 'false');
}

function clearValidation() {
  setFieldError('titleError', elements.inputTitle, '');
  setFieldError('bodyError', elements.inputBody, '');
  setFieldError('channelsError', null, '');
  elements.formError.textContent = '';
  elements.recipientFields.querySelectorAll('.recipient-error').forEach((error) => { error.textContent = ''; });
  elements.recipientFields.querySelectorAll('input').forEach((input) => input.setAttribute('aria-invalid', 'false'));
}

function selectedChannels() {
  return [...document.querySelectorAll('input[name="channel"]:checked')].map((input) => input.value);
}

function validateForm(channels) {
  clearValidation();
  let firstInvalid = null;
  const title = elements.inputTitle.value.trim();
  const body = elements.inputBody.value.trim();

  if (!title) {
    setFieldError('titleError', elements.inputTitle, 'Enter a title.');
    firstInvalid ??= elements.inputTitle;
  }
  if (!body) {
    setFieldError('bodyError', elements.inputBody, 'Enter a message.');
    firstInvalid ??= elements.inputBody;
  }
  if (channels.length === 0) {
    setFieldError('channelsError', null, 'Choose at least one channel.');
    firstInvalid ??= document.querySelector('input[name="channel"]');
  }

  for (const channel of channels.filter((name) => name !== 'push')) {
    const input = elements.recipientFields.querySelector(`[data-recipient="${channel}"]`);
    if (!input?.value.trim()) {
      const error = elements.recipientFields.querySelector(`[data-error="${channel}"]`);
      error.textContent = `Enter a ${ADDRESS_LABELS[channel].toLowerCase()} recipient.`;
      input?.setAttribute('aria-invalid', 'true');
      firstInvalid ??= input;
    }
  }
  firstInvalid?.focus();
  return !firstInvalid;
}

function randomToken() {
  return generateUUID().replaceAll('-', '').slice(0, 10);
}

function recipientForSend(channel, base, scenario, token) {
  if (channel === 'email') {
    const [local = 'demo', domain = 'example.test'] = base.trim().split('@');
    if (scenario === 'transient') return `${local}-transient-fail-${token}@${domain}`;
    if (scenario === 'permanent') return `${local}-permanent-fail-${token}@${domain}`;
    return `${local}-${token}@${domain}`;
  }

  if (scenario === 'transient') return `+1555-transient-fail-${token}`;
  if (scenario === 'permanent') return `+1555-permanent-fail-${token}`;
  const digits = base.replace(/[^\d+]/g, '') || '+15555550101';
  return `${digits}-${token}`;
}

async function sendNotification(event) {
  event.preventDefault();
  const channels = selectedChannels();
  if (!validateForm(channels)) return;

  const title = elements.inputTitle.value.trim();
  const body = elements.inputBody.value.trim();
  const scenario = elements.scenarioSelect.value;
  const token = randomToken();
  const requestChannels = {};

  for (const channel of channels) {
    if (channel === 'push') {
      requestChannels.push = state.userId;
      continue;
    }
    const input = elements.recipientFields.querySelector(`[data-recipient="${channel}"]`);
    const recipient = recipientForSend(channel, state.recipientBases[channel], scenario, token);
    input.value = recipient;
    requestChannels[channel] = recipient;
  }

  state.sending = true;
  elements.sendBtn.disabled = true;
  elements.sendBtn.textContent = 'Sending…';
  elements.formError.textContent = '';

  try {
    const response = await apiFetch('POST', '/notifications', {
      recipientUserId: state.userId,
      title,
      body,
      channels: requestChannels,
    });

    if (!response.ok) {
      const result = await responseJson(response);
      const detail = result?.detail || result?.title || `The API returned ${response.status}.`;
      elements.formError.textContent = typeof detail === 'string'
        ? detail
        : 'The API rejected this notification. Check the fields and try again.';
      addActivity(`POST /notifications returned ${response.status}.`);
      return;
    }

    const notification = await responseJson(response);
    if (!notification?.id) throw new Error('The API response did not include a notification ID.');
    upsertNotification(notification);
    stopPolling();
    state.selectedId = notification.id;
    state.selectedNotification = notification;
    renderInbox();
    renderDelivery(notification);
    addActivity(`Notification ${shortId(notification.id)} accepted (${channels.join(', ')}).`);
    void syncUnreadCount();
    void refreshSelectedNotification(notification.id);
  } catch (error) {
    elements.formError.textContent = `Could not send this notification. ${error.message}`;
  } finally {
    state.sending = false;
    elements.sendBtn.disabled = false;
    elements.sendBtn.textContent = 'Send notification';
  }
}

function stopPolling() {
  if (state.pollTimer) {
    clearTimeout(state.pollTimer);
    state.pollTimer = null;
  }
  state.pollBusy = false;
}

function recordObservedRetries(notification) {
  for (const delivery of notification.deliveries ?? []) {
    if (delivery.retryCount > 0) {
      const key = `${notification.id}:${delivery.channel}`;
      state.observedAttempts.set(key, {
        retryCount: delivery.retryCount,
        errorMessage: delivery.errorMessage ?? '',
      });
    }
  }
}

async function refreshSelectedNotification(id) {
  if (state.selectedId !== id) return;
  try {
    const response = await apiFetch('GET', `/notifications/${encodeURIComponent(id)}`);
    if (!response.ok) {
      if (response.status === 404) {
        addActivity(`Notification ${shortId(id)} is no longer available.`);
        stopPolling();
        return;
      }
      throw new Error(`The API returned ${response.status}.`);
    }
    const notification = await responseJson(response);
    if (!notification || state.selectedId !== id) return;
    recordObservedRetries(notification);
    state.selectedNotification = notification;
    upsertNotification(notification);
    renderDelivery(notification);

    const stillPending = (notification.deliveries ?? []).some((delivery) => delivery.status === 'pending');
    if (stillPending) schedulePoll(id);
    else stopPolling();
  } catch (error) {
    addActivity(`Delivery status refresh failed: ${error.message}`);
    if (state.selectedId === id) schedulePoll(id, 1500);
  }
}

function schedulePoll(id, delay = POLL_INTERVAL) {
  if (state.selectedId !== id || state.pollTimer) return;
  state.pollTimer = window.setTimeout(async () => {
    state.pollTimer = null;
    if (state.selectedId !== id || state.pollBusy) return;
    state.pollBusy = true;
    await refreshSelectedNotification(id);
    state.pollBusy = false;
  }, delay);
}

async function selectNotification(id) {
  if (state.selectedId !== id) stopPolling();
  state.selectedId = id;
  renderInbox();
  const item = state.notifications.find((notification) => notification.id === id);
  if (item) renderDelivery(item);
  await refreshSelectedNotification(id);
}

function element(tag, className, text) {
  const node = document.createElement(tag);
  if (className) node.className = className;
  if (text !== undefined) node.textContent = text;
  return node;
}

function statusForDelivery(delivery, notificationId) {
  const observed = state.observedAttempts.get(`${notificationId}:${delivery.channel}`);
  if (delivery.status === 'sent') {
    return observed ? { key: 'sent', label: 'Sent', note: 'Recovered after a failed attempt.' } : { key: 'sent', label: 'Sent', note: '' };
  }
  if (delivery.status === 'failed') return { key: 'failed', label: 'Failed', note: '' };
  if (delivery.retryCount > 0) return { key: 'retry', label: 'Retrying', note: `Failed attempts recorded: ${delivery.retryCount} of 3.` };
  return { key: 'pending', label: 'Pending', note: 'Failed attempts recorded: 0 of 3.' };
}

function renderDelivery(notification) {
  const previous = state.deliverySnapshots.get(notification.id);
  const snapshot = new Map((notification.deliveries ?? []).map((delivery) => [
    delivery.channel,
    {
      status: delivery.status,
      retryCount: delivery.retryCount,
      errorMessage: delivery.errorMessage ?? '',
    },
  ]));
  if (!previous) {
    elements.deliveryAnnouncement.textContent = `Delivery progress loaded for ${notification.title || 'notification'}. ${(notification.deliveries ?? []).map(describeDelivery).join('. ')}.`;
  } else {
    const changed = (notification.deliveries ?? []).filter((delivery) => {
      const old = previous.get(delivery.channel);
      return !old || old.status !== delivery.status || old.retryCount !== delivery.retryCount || old.errorMessage !== (delivery.errorMessage ?? '');
    });
    if (changed.length > 0) {
      elements.deliveryAnnouncement.textContent = changed.map(describeDelivery).join('. ') + '.';
    }
  }
  state.deliverySnapshots.set(notification.id, snapshot);

  elements.deliveryContent.replaceChildren();
  elements.aggregateStatus.hidden = false;
  const aggregate = notification.status || 'pending';
  elements.aggregateStatus.dataset.status = aggregate;
  elements.aggregateStatus.textContent = aggregate.charAt(0).toUpperCase() + aggregate.slice(1);
  elements.deliverySummary.textContent = `${(notification.deliveries ?? []).length} channel${notification.deliveries?.length === 1 ? '' : 's'} · ${new Date(notification.createdAt).toLocaleTimeString([], { hour: 'numeric', minute: '2-digit' })}`;

  const message = element('div', 'delivery-message');
  message.append(
    element('strong', '', notification.title || 'Notification'),
    element('p', '', `Recipient session: ${notification.recipientUserId || ''}`),
    element('p', 'message-body', notification.body || ''),
  );
  elements.deliveryContent.append(message);

  const table = element('table', 'delivery-table');
  table.setAttribute('aria-label', 'Delivery progress by channel');
  const head = document.createElement('thead');
  head.setAttribute('role', 'rowgroup');
  const headerRow = document.createElement('tr');
  headerRow.setAttribute('role', 'row');
  for (const label of ['Channel', 'State', 'Recipient']) {
    const heading = element('th', '', label);
    heading.setAttribute('role', 'columnheader');
    headerRow.append(heading);
  }
  head.append(headerRow);
  const body = document.createElement('tbody');
  body.setAttribute('role', 'rowgroup');

  for (const delivery of notification.deliveries ?? []) {
    const row = document.createElement('tr');
    row.setAttribute('role', 'row');
    const channel = element('td', 'delivery-channel', LABELS[delivery.channel] || delivery.channel || 'Channel');
    channel.setAttribute('role', 'cell');
    const stateCell = document.createElement('td');
    stateCell.setAttribute('role', 'cell');
    const deliveryState = element('span', 'delivery-state', statusForDelivery(delivery, notification.id).label);
    const stateInfo = statusForDelivery(delivery, notification.id);
    deliveryState.dataset.status = stateInfo.key;
    stateCell.append(deliveryState);

    if (stateInfo.note) stateCell.append(element('span', 'delivery-meta', stateInfo.note));
    if (delivery.status === 'failed') {
      stateCell.append(element('span', 'delivery-meta', `Failed attempts recorded: ${delivery.retryCount} of 3.`));
    }
    const recipientCell = document.createElement('td');
    recipientCell.setAttribute('role', 'cell');
    recipientCell.append(element('span', 'delivery-recipient-label', 'Recipient'));
    recipientCell.append(element('span', 'delivery-recipient-text', delivery.recipient || '—'));
    if (delivery.errorMessage) {
      const error = element('span', 'delivery-error', delivery.errorMessage);
      error.dataset.recovering = delivery.status === 'pending' ? 'true' : 'false';
      recipientCell.append(error);
    } else if (delivery.status === 'sent' && state.observedAttempts.has(`${notification.id}:${delivery.channel}`)) {
      const priorError = state.observedAttempts.get(`${notification.id}:${delivery.channel}`).errorMessage;
      if (priorError) {
        const recovered = element('span', 'delivery-error', `Recovered. Earlier error: ${priorError}`);
        recovered.dataset.recovering = 'true';
        recipientCell.append(recovered);
      }
    }

    row.append(channel, stateCell, recipientCell);
    body.append(row);
  }

  table.append(head, body);
  elements.deliveryContent.append(table);
}

function describeDelivery(delivery) {
  const channel = LABELS[delivery.channel] || delivery.channel || 'Channel';
  if (delivery.status === 'sent') return `${channel} sent`;
  if (delivery.status === 'failed') return `${channel} failed after ${delivery.retryCount} attempts`;
  if (delivery.retryCount > 0) return `${channel} is retrying after ${delivery.retryCount} failed attempt${delivery.retryCount === 1 ? '' : 's'}`;
  return `${channel} is pending`;
}

function renderEmptyDelivery() {
  elements.deliveryContent.replaceChildren(elements.deliveryEmpty);
  elements.deliveryAnnouncement.textContent = '';
  elements.aggregateStatus.hidden = true;
  elements.deliverySummary.textContent = 'The channel-by-channel result will appear here.';
}

function relativeTime(value) {
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return '';
  const minutes = Math.max(0, Math.floor((Date.now() - date.getTime()) / 60000));
  if (minutes < 1) return 'Just now';
  if (minutes < 60) return `${minutes} min ago`;
  const hours = Math.floor(minutes / 60);
  if (hours < 24) return `${hours} hr ago`;
  return date.toLocaleDateString();
}

function renderInbox() {
  const notifications = state.unreadOnly
    ? state.notifications.filter(isUnreadPush)
    : state.notifications;
  elements.notificationList.replaceChildren();

  if (state.loadingInbox) {
    elements.inboxState.textContent = 'Loading notifications…';
    return;
  }

  elements.inboxState.replaceChildren();
  if (state.inboxError) {
    elements.inboxState.append(document.createTextNode(state.inboxError));
    const retry = element('button', 'text-button inbox-retry', 'Try again');
    retry.type = 'button';
    retry.addEventListener('click', () => {
      state.loadingInbox = true;
      state.inboxError = '';
      void Promise.all([loadNotifications(), syncUnreadCount()]);
    });
    elements.inboxState.append(document.createTextNode(' '), retry);
  } else {
    elements.inboxState.textContent = notifications.length === 0
      ? (state.unreadOnly ? 'No unread push notifications.' : 'No notifications in this session yet. Send one above to see it here.')
      : '';
  }

  for (const notification of notifications) {
    const unread = isUnreadPush(notification);
    const item = element('li', `notification-item${unread ? ' unread' : ''}`);
    item.dataset.notificationId = notification.id;
    const main = element('div', 'notification-main');
    const titleRow = element('div', 'notification-title-row');
    titleRow.append(
      element('span', 'notification-title', notification.title || 'Untitled notification'),
      element('time', 'notification-time', relativeTime(notification.createdAt)),
    );
    main.append(titleRow, element('p', 'notification-body', notification.body || ''));
    const details = element('button', 'notification-details', 'View delivery');
    details.type = 'button';
    details.addEventListener('click', () => { void selectNotification(notification.id); });
    main.append(details);
    item.append(main);

    if (unread) {
      const read = element('button', 'text-button read-button', 'Mark as read');
      read.type = 'button';
      read.setAttribute('aria-label', `Mark ${notification.title || 'notification'} as read`);
      read.addEventListener('click', () => { void markAsRead(notification.id); });
      item.append(read);
    }

    elements.notificationList.append(item);
  }
}

async function markAsRead(id) {
  const notification = state.notifications.find((item) => item.id === id);
  if (!notification || !hasPush(notification) || notification.isRead) return;
  try {
    const response = await apiFetch('PATCH', `/notifications/${encodeURIComponent(id)}/read`);
    if (!response.ok) throw new Error(`The API returned ${response.status}.`);
    notification.isRead = true;
    notification.readAt = new Date().toISOString();
    renderUnreadCount();
    renderInbox();
    if (state.selectedId === id) renderDelivery(state.selectedNotification || notification);
    void syncUnreadCount();
    addActivity(`Marked notification ${shortId(id)} as read.`);
  } catch (error) {
    addActivity(`Could not mark notification as read: ${error.message}`);
  }
}

async function markAllAsRead() {
  if (state.unreadCount === 0) return;
  try {
    const query = new URLSearchParams({ userId: state.userId });
    const response = await apiFetch('PATCH', `/notifications/read-all?${query}`);
    if (!response.ok) throw new Error(`The API returned ${response.status}.`);
    for (const notification of state.notifications) {
      if (hasPush(notification)) {
        notification.isRead = true;
        notification.readAt = new Date().toISOString();
      }
    }
    state.unreadCount = 0;
    renderUnreadCount();
    renderInbox();
    addActivity('Marked all push notifications as read.');
  } catch (error) {
    addActivity(`Could not mark notifications as read: ${error.message}`);
  }
}

function renderRecipientFields() {
  const channels = selectedChannels().filter((channel) => channel !== 'push');
  elements.recipientFields.replaceChildren();
  for (const channel of channels) {
    const group = element('div', 'recipient-group');
    const label = element('label', 'recipient-label', ADDRESS_LABELS[channel]);
    label.htmlFor = `recipient-${channel}`;
    const input = element('input', 'recipient-input');
    input.id = `recipient-${channel}`;
    input.dataset.recipient = channel;
    input.type = channel === 'email' ? 'email' : 'tel';
    input.autocomplete = channel === 'email' ? 'email' : 'tel';
    input.value = state.recipientBases[channel];
    input.setAttribute('aria-describedby', `recipient-error-${channel}`);
    input.addEventListener('input', () => {
      state.recipientBases[channel] = input.value;
      localStorage.setItem(`notifhub_addr_${channel}`, input.value);
    });
    const error = element('p', 'field-error recipient-error');
    error.id = `recipient-error-${channel}`;
    error.dataset.error = channel;
    group.append(label, input);
    group.append(error);
    elements.recipientFields.append(group);
  }
}

function updateScenarioHelp() {
  const text = {
    deliver: 'Email, SMS, and WhatsApp deliver normally. Push is delivered in real time.',
    transient: 'Each queued channel fails once, then recovers on retry. Push is delivered in real time.',
    permanent: 'Each queued channel fails all 3 attempts. Push is delivered in real time.',
  };
  elements.scenarioNote.textContent = text[elements.scenarioSelect.value] || text.deliver;
}

async function startNewSession() {
  const newId = generateUUID();
  stopPolling();
  try {
    await rejoinHub(newId);
  } catch (error) {
    addActivity(`Could not join the new SignalR group: ${error.message}`);
  }
  state.notifications = [];
  state.selectedId = null;
  state.selectedNotification = null;
  state.unreadCount = 0;
  state.loadingInbox = true;
  renderUnreadCount();
  renderInbox();
  renderEmptyDelivery();
  await Promise.all([loadNotifications(), syncUnreadCount()]);
}

document.querySelectorAll('input[name="channel"]').forEach((input) => {
  input.addEventListener('change', renderRecipientFields);
});

elements.composerForm.addEventListener('submit', (event) => { void sendNotification(event); });
elements.scenarioSelect.addEventListener('change', updateScenarioHelp);
elements.newSessionBtn.addEventListener('click', () => { void startNewSession(); });
elements.toggleUnreadBtn.addEventListener('click', () => {
  state.unreadOnly = !state.unreadOnly;
  elements.toggleUnreadBtn.setAttribute('aria-pressed', String(state.unreadOnly));
  state.loadingInbox = true;
  state.inboxError = '';
  void loadNotifications();
});
elements.markAllReadBtn.addEventListener('click', () => { void markAllAsRead(); });

for (const channel of ['email', 'sms', 'whatsapp']) {
  const stored = localStorage.getItem(`notifhub_addr_${channel}`);
  if (stored) state.recipientBases[channel] = stored;
}

applyUserId(loadOrCreateUserId());
renderRecipientFields();
renderEmptyDelivery();
updateScenarioHelp();
renderUnreadCount();
renderInbox();
updateConnection();
void Promise.all([connectHub(), loadNotifications(), syncUnreadCount()]);
