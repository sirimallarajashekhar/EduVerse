// Thin presentation adapter. All business decisions are made by the tenant-scoped API.
(() => {
  const $ = (id) => document.getElementById(id),val = (id) => $(id)?.value;
  const campus = () => val('campus'),token = document.querySelector('[name="__RequestVerificationToken"]')?.value;
  const status = (message) => {$('status') ? $('status').textContent = message : void 0;};
  let periods = [],years = [],catalog = [],people = [],students = [],assignments = [],enrollments = [];
  const get = async (url) => {
    const response = await fetch(url, { headers: { Accept: 'application/json' } });
    if (!response.ok) throw Error('Unable to load data (' + response.status + ').');
    return response.json();
  };
  const api = async (route, method = 'GET', payload = null, query = {}) => {
    const url = new URL('/bff/attendance/' + route, window.location.origin);
    if (method === 'GET') query.campusId = campus();
    for (const [key, value] of Object.entries(query)) if (value !== null && value !== undefined) url.searchParams.set(key, value);
    const response = await fetch(url.pathname + url.search, {
      method, headers: { Accept: 'application/json', ...(method === 'POST' ? { 'Content-Type': 'application/json', RequestVerificationToken: token } : {}) },
      ...(payload ? { body: JSON.stringify(payload) } : {})
    });
    if (!response.ok) {
      const data = await response.json().catch(() => null);
      throw Error(data?.message || 'Operation rejected (' + response.status + '). Check active enrollment, holiday, schedule or permissions.');
    }
    return response.status === 204 ? null : response.json();
  };
  const select = (id, items, label, emptyLabel) => {
    const target = $(id);target?.replaceChildren();
    if (emptyLabel) {const opt = document.createElement('option');opt.value = '';opt.textContent = emptyLabel;target?.append(opt);}
    for (const item of items) {const opt = document.createElement('option');opt.value = item.id;opt.textContent = label(item);target?.append(opt);}
  };
  const list = (id, items, label) => {
    const target = $(id);target?.replaceChildren();
    for (const item of items) {const li = document.createElement('li');li.textContent = label(item);target?.append(li);}
    window.evEmpty?.(target);
  };
  const run = async (work) => {try {await work();status('Attendance administration ready.');} catch (e) {status(e.message);}};
  // Student and staff attendance live on separate pages and load independently.
  async function refreshStudentAttendance() {
    const enrollmentId = val('enrollment');
    if (!campus() || !enrollmentId) {window.evEmpty?.($('student-marks'), 'Select a student enrollment to see attendance.');return;}
    const [marks, summary] = await Promise.all([
    api('students', 'GET', null, { enrollmentId }),
    api('students/summary', 'GET', null, { enrollmentId })]
    );
    list('student-marks', marks, (m) => m.date + ' · ' + m.scope + ' ' + m.status);
    $('student-summary') ? $('student-summary').textContent = 'Daily records: ' + summary.total +
    ' · Present ' + summary.present + ' · Absent ' + summary.absent +
    ' · Late ' + summary.late + ' · Excused ' + summary.excused +
    ' · Attendance ' + summary.attendancePercent + '%' : void 0;
  }
  async function refreshStaffAttendance() {
    if (!campus() || !val('staff-date')) return;
    const staff = await api('staff', 'GET', null, { date: val('staff-date') });
    list('staff-marks', staff, (m) => (people.find((p) => p.id === m.staffUserId)?.displayName || m.staffUserId) + ' · ' + m.status);
  }
  function updateTeachers() {
    const subject = val('subject'),year = val('year');
    const assignedIds = new Set(assignments.filter((a) => a.subjectId === subject && a.academicYearId === year).map((a) => a.facultyUserId));
    select('teacher', people.filter((p) => assignedIds.has(p.id)), (p) => p.displayName + ' (' + p.email + ')', 'Select assigned teacher');
  }
  async function updateSlots() {
    if (!campus() || !val('year')) {window.evEmpty?.($('timetable-list'), 'Select an academic year to see its timetable.');return;}
    const slots = await api('timetable', 'GET', null, { academicYearId: val('year') });
    const lookup = (id) => {const x = [...catalog, ...periods, ...people].find((item) => item.id === id);return x?.name || x?.displayName || id;};
    const days = ['Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday', 'Sunday'];
    list('timetable-list', slots, (s) => (days[s.dayOfWeek - 1] || s.dayOfWeek) + ' · ' + lookup(s.classItemId) + ' · ' + lookup(s.subjectId) + ' · ' + lookup(s.periodId));
    updateTeachers();
  }
  async function refresh() {
    if (!campus()) return;
    const base = campus();
    [periods, years, catalog, assignments, students, people] = await Promise.all([
    api('periods'),
    get('/bff/academic/years?campusId=' + base),
    get('/bff/academic/catalog?campusId=' + base),
    get('/bff/academic/faculty-assignments?campusId=' + base),
    get('/bff/students?campusId=' + base),
    get('/bff/identity/users')]
    );
    select('year', years, (x) => x.name, 'Select academic year');
    select('class', catalog.filter((x) => ['GRADE', 'CLASS', 'SECTION', 'COURSE', 'BATCH'].includes(x.kind)), (x) => x.kind + ' · ' + x.name, 'Select class');
    select('subject', catalog.filter((x) => x.kind === 'SUBJECT'), (x) => x.name, 'Select subject');
    select('slot-period', periods, (x) => x.code + ' · ' + x.name, 'Select period');
    select('staff', people, (x) => x.displayName + ' (' + x.email + ')', 'Select staff');
    select('mark-period', periods, (x) => x.name, 'Daily attendance');
    list('period-list', periods, (x) => x.code + ' · ' + x.name + ' (' + x.startsAt + '–' + x.endsAt + ')');
    enrollments = (await Promise.all(students.map(async (student) => ({
      student, items: await get('/bff/students/' + student.id + '/enrollments?campusId=' + base)
    })))).flatMap((x) => x.items.filter((e) => e.status === 'ACTIVE').map((e) => ({ ...e, studentName: x.student.givenName + ' ' + x.student.familyName })));
    select('enrollment', enrollments, (e) => e.studentName + ' · ' + (catalog.find((i) => i.id === e.academicItemId)?.name || 'Enrollment'), 'Select student enrollment');
    // View-only pages have no form to fill in, so show the first record's data immediately.
    if (!$('timetable-form') && years.length && $('year')) $('year').value = years[0].id;
    if (!$('student-mark-form') && enrollments.length && $('enrollment')) $('enrollment').value = enrollments[0].id;
    await updateSlots();
    await refreshStudentAttendance();
    await refreshStaffAttendance();
    const metrics = await api('dashboard');
    $('dashboard') ? $('dashboard').textContent = 'Periods ' + metrics.periods + ' · Timetable allocations ' + metrics.timetableSlots +
    ' · Student attendance records ' + metrics.studentMarks + ' · Staff attendance records ' + metrics.staffMarks : void 0;
  }
  function submit(form, work) {
    $(form)?.addEventListener('submit', (event) => {
      event.preventDefault();
      run(async () => {await work();$(form)?.reset();await refresh();});
    });
  }
  submit('period-form', () => api('periods', 'POST', { campusId: campus(),
    code: val('period-code'), name: val('period-name'), startsAt: val('period-start'),
    endsAt: val('period-end') }));
  submit('timetable-form', () => api('timetable', 'POST', {
    campusId: campus(), academicYearId: val('year'), classItemId: val('class'),
    subjectId: val('subject'), periodId: val('slot-period'),
    teacherId: val('teacher'), dayOfWeek: Number(val('weekday'))
  }));
  submit('student-mark-form', () => api('students', 'POST', {
    campusId: campus(), enrollmentId: val('enrollment'), date: val('student-date'),
    periodId: val('mark-period') || null, status: val('student-status'),
    remarks: val('student-remarks') || null
  }));
  submit('staff-mark-form', () => api('staff', 'POST', {
    campusId: campus(), staffUserId: val('staff'), date: val('staff-date'),
    status: val('staff-status'), remarks: val('staff-remarks') || null
  }));
  $('campus')?.addEventListener('change', () => run(refresh));
  $('year')?.addEventListener('change', () => run(updateSlots));
  $('subject')?.addEventListener('change', updateTeachers);
  $('enrollment')?.addEventListener('change', () => run(refreshStudentAttendance));
  $('staff-date')?.addEventListener('change', () => run(refreshStaffAttendance));
  const localToday = new Date(Date.now() - new Date().getTimezoneOffset() * 60000).toISOString().slice(0, 10);
  $('student-date') ? $('student-date').value = localToday : void 0;$('staff-date') ? $('staff-date').value = localToday : void 0;
  run(async () => {
    const campuses = await get('/bff/institution-admin/campuses');
    select('campus', campuses, (c) => c.name + ' (' + c.code + ')', 'Select campus');
    if (campuses.length) {$('campus') ? $('campus').value = campuses[0].id : void 0;await refresh();} else
    status('Create a campus before recording attendance.');
  });
})();
