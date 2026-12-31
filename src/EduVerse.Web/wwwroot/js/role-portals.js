// Role-specific presentation only. All permissions and row ownership are verified by the REST API.
(async () => {
  const el = (id) => document.getElementById(id);
  const notice = (message, error = false) => {
    if (el('portal-message')) {el('portal-message') ? el('portal-message').textContent = message : void 0;
      el('portal-message') ? el('portal-message').className = error ? 'mt-3 text-danger' : 'mt-3 text-success' : void 0;}
  };
  const route = window.location.pathname.split('/activities/')[0];
  const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
  const token = el('portal-token')?.querySelector('[name="__RequestVerificationToken"]')?.value;
  async function api(path, method = 'GET', body) {
    const headers = { Accept: 'application/json' };
    if (method !== 'GET') {headers.RequestVerificationToken = token;headers['Content-Type'] = 'application/json';}
    const response = await fetch('/bff/portals/' + path, { method, headers, body: body === undefined ? undefined : JSON.stringify(body) });
    if (!response.ok) {
      if (response.status === 403 && /\/(fees|receipts)\?/.test(path)) throw new Error('Fees are not available for your institution.');
      const data = await response.json().catch(() => null);
      throw new Error(data?.message || 'API denied the request (' + response.status + ').');
    }
    return response.status === 204 ? null : response.json();
  }
  function make(tag, text, className) {const node = document.createElement(tag);node.textContent = text ?? '';
    if (className) node.className = className;return node;}
  function renderList(host, items, description) {
    if (!host) return;
    host.replaceChildren();
    if (!items.length) {host.append(make('p', 'No ' + description + ' found.', 'text-secondary'));return;}
    const list = make('ul', null, 'list-group list-group-flush');
    for (const item of items) list.append(make('li', item, 'list-group-item px-0'));
    host.append(list);
  }
  const money = (value) => '₹' + Number(value).toLocaleString('en-IN', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
  const day = (value) => new Date(value).toLocaleDateString('en-IN', { day: '2-digit', month: 'short', year: 'numeric' });
  function renderTable(host, headings, rows) {
    const wrap = make('div', null, 'table-responsive'), table = make('table', null, 'table table-sm');
    const head = make('tr'), body = document.createElement('tbody'), top = document.createElement('thead');
    for (const heading of headings) {const cell = make('th', heading);cell.scope = 'col';head.append(cell);}
    for (const row of rows) {
      const line = make('tr');
      for (const value of row) {
        const cell = make('td');cell.append(value);line.append(cell);
      }
      body.append(line);
    }
    top.append(head);table.append(top, body);wrap.append(table);host.append(wrap);
  }
  function renderFees(host, fees) {
    if (!fees.length) {renderList(host, [], 'fees');return;}
    const total = (key) => fees.reduce((sum, x) => sum + Number(x[key]), 0);
    host.replaceChildren(make('p', total('balance') > 0 ? 'Total to pay: ' + money(total('balance')) +
    (total('overdue') > 0 ? ' · Overdue: ' + money(total('overdue')) : '') : 'Everything is paid.', 'fw-semibold'));
    renderTable(host, ['Fee', 'Amount', 'Discount', 'Paid', 'Balance', 'Next payment'], fees.map((x) => [
    x.fee + (x.billingMonth ? ' · ' + x.billingMonth : '') + ' · ' + x.group,
    money(x.amount), money(x.discount), money(x.paid), money(x.balance),
    x.nextDueOn ? money(x.nextDueAmount) + (x.overdue > 0 ? ' was due ' : ' by ') + day(x.nextDueOn + 'T00:00:00') : 'Paid']));
  }
  function renderReceipts(host, receipts) {
    if (!receipts.length) {renderList(host, [], 'receipts');return;}
    host.replaceChildren();
    renderTable(host, ['Date', 'Fee', 'Amount', 'Method', 'Receipt'], receipts.map((x) => {
      const link = make('a', 'Download');
      const text = ['EduVerse | Fee Receipt', 'Receipt: ' + x.receiptNumber, 'Institution: ' + x.institution, 'Student: ' + x.student,
      'Admission Number: ' + x.admissionNumber, 'Fee: ' + x.fee, 'Amount: INR ' + Number(x.amount).toFixed(2),
      ...(x.refunded > 0 ? ['Refunded: INR ' + Number(x.refunded).toFixed(2)] : []),
      'Collected (UTC): ' + x.collectedUtc, 'Method: ' + x.method].join('\n');
      link.href = 'data:text/plain;charset=utf-8,' + encodeURIComponent(text);
      link.download = 'eduverse-receipt-' + x.receiptNumber + '.txt';
      link.setAttribute('aria-label', 'Download receipt ' + x.receiptNumber);
      return [day(x.collectedUtc), x.fee, money(x.amount) + (x.refunded > 0 ? ' (' + money(x.refunded) + ' refunded)' : ''),
      x.method.replaceAll('_', ' '), link];
    }));
  }
  function query(campus) {return '?campusId=' + encodeURIComponent(campus);}
  async function loadOwn(kind) {
    const links = await api(kind === 'parent' ? 'parent/children' : 'student/me');
    const host = el('links');host?.replaceChildren();
    if (!links.length) {notice('No linked profiles. Ask your institution administrator to verify your account.');return;}
    if (!host) return;
    for (const link of links) {
      const option = make('option', link.studentName + ' · ' + link.campusName);
      option.value = link.studentId; host.append(option);
    }
    host.addEventListener('change', () => {
      const selected = links.find(link => link.studentId === host.value);
      if (selected) openStudent(kind, selected);
    });
    await openStudent(kind, links[0]);
  }
  async function openStudent(kind, link) {
    try {
      const base = kind === 'parent' ? 'parent/children/' + link.studentId : 'student/' + link.studentId;
      const suffix = query(link.campusId);
      // Each activity page shows one section; ask only for what is on it.
      const sections = ['attendance', 'results', 'timetable', 'assignments', 'notices', 'fees', 'receipts'].filter(el);
      const data = await Promise.all(sections.map((section) => api(base + '/' + section + suffix)));
      sections.forEach((section, i) => {
        if (section === 'fees') {renderFees(el(section), data[i]);return;}
        if (section === 'receipts') {renderReceipts(el(section), data[i]);return;}
        const items = data[i];const rows = items.map((x) => {
          if (section === 'attendance') return x.date + ' · ' + x.status + ' (' + x.scope + ')';
          if (section === 'results') return x.exam + ' · ' + x.percentage + '% · ' + (x.passed ? 'Passed' : 'Not passed');
          if (section === 'notices') return x.title + ' — ' + x.body;
          if (section === 'timetable') return (['Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday', 'Sunday'][x.dayOfWeek - 1] || 'Day ' + x.dayOfWeek) + ' · ' + x.class + ' · ' + x.subject +
          ' (' + String(x.startsAt).slice(0, 5) + '–' + String(x.endsAt).slice(0, 5) + ')';
          return x.title + ' · Due ' + new Date(x.dueUtc).toLocaleDateString() + ' · ' + x.instructions;
        });
        renderList(el(section), rows, section);
      });
      notice('Student records loaded.');
    } catch (e) {notice(e.message, true);}
  }
  async function loadTeacher() {
    document.dispatchEvent(new Event('ev:reload-choices'));
  }
  function validateCampus() {const campus = el('campus')?.value?.trim();
    if (!uuid.test(campus)) throw new Error('Choose your campus first.');return campus;}
  function requireUuid(id, name) {const value = el(id)?.value?.trim();
    if (!uuid.test(value)) throw new Error('Choose a ' + name + '.');return value;}
  if (route === '/portal/teacher') {
    el('load-classes')?.addEventListener('click', loadTeacher);
    el('campus')?.addEventListener('change',loadTeacher);
    el('on') ? el('on').value = new Date().toISOString().slice(0, 10) : void 0;
    el('lesson-form')?.addEventListener('submit', async (event) => {
      event.preventDefault();
      try {
        const result = await api('teacher/lessons', 'POST', {
          campusId: validateCampus(), academicYearId: requireUuid('lesson-year', 'academic year'),
          classId: requireUuid('lesson-class', 'class'),
          subjectId: requireUuid('lesson-subject', 'subject'),
          title: el('lesson-title')?.value?.trim(), body: el('lesson-body')?.value?.trim(), resourceUrl: null
        });
        notice('Draft lesson created: ' + result.title);
        el('lesson-form')?.reset();await loadTeacher();
      } catch (e) {notice(e.message, true);}
    });
    el('attendance-form')?.addEventListener('submit', async (event) => {
      event.preventDefault();
      try {
        const period = el('period')?.value?.trim();
        if (period && !uuid.test(period)) throw new Error('Invalid period UUID.');
        const response = await api('teacher/attendance', 'POST', {
          campusId: validateCampus(), enrollmentId: requireUuid('enrollment', 'enrollment'),
          date: el('on')?.value, periodId: period || null, status: el('attendance-status')?.value, remarks: null
        });
        notice('Attendance saved for ' + response.date + '.');
      } catch (e) {notice(e.message, true);}
    });
    el('marks-form')?.addEventListener('submit', async (event) => {
      event.preventDefault();
      try {
        const absent = el('absent')?.checked;
        const value = el('marks')?.value;
        if (!absent && (value === '' || !Number.isFinite(Number(value)) || Number(value) < 0))
        throw new Error('Enter valid marks.');
        await api('teacher/marks', 'POST', {
          campusId: validateCampus(), assessmentId: requireUuid('assessment', 'assessment'),
          enrollmentId: requireUuid('marks-enrollment', 'enrollment'), marks: absent ? null : Number(value), isAbsent: absent
        });
        notice('Assessment marks saved.');
      } catch (e) {notice(e.message, true);}
    });
  } else if (route === '/portal/parent') {
    try {await loadOwn('parent');} catch (e) {notice(e.message, true);}
  } else if (route === '/portal/student') {
    try {await loadOwn('student');} catch (e) {notice(e.message, true);}
  }
})();
