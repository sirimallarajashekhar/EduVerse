// Presentation only. The API checks admin rights, the student's status and the parent/guardian email match.
(async function () {
  const form = document.getElementById('link-form');
  if (!form) return;
  const $ = (id) => document.getElementById(id);
  const message = (text) => { $('link-message').textContent = text; };
  const get = async (url) => {
    const response = await fetch(url, { headers: { Accept: 'application/json' } });
    if (!response.ok) throw new Error('Could not load data (' + response.status + ').');
    return response.json();
  };
  function fill(id, rows, label, empty) {
    const host = $(id);
    host.replaceChildren();
    const first = document.createElement('option');
    first.value = '';
    first.textContent = empty;
    host.append(first);
    for (const row of rows) {
      const option = document.createElement('option');
      option.value = row.id;
      option.textContent = label(row);
      host.append(option);
    }
  }
  async function loadStudents() {
    fill('link-student', [], () => '', 'Select student');
    if (!$('link-campus').value) return;
    const students = await get('/bff/students?campusId=' + encodeURIComponent($('link-campus').value));
    fill('link-student', students.filter((s) => s.status === 'ACTIVE'),
    (s) => s.givenName + ' ' + s.familyName + ' · ' + s.admissionNumber, 'Select student');
  }
  try {
    const [campuses, users] = await Promise.all([get('/bff/institution-admin/campuses'), get('/bff/identity/users')]);
    fill('link-campus', campuses, (c) => c.name + ' (' + c.code + ')', 'Select campus');
    fill('link-user', users, (u) => u.displayName + ' (' + u.email + ')', 'Select login');
    if (campuses.length) { $('link-campus').value = campuses[0].id; await loadStudents(); }
    else message('Create a campus and a student first.');
  } catch (error) { message(error.message); }
  $('link-campus').addEventListener('change', () => loadStudents().catch((e) => message(e.message)));
  form.addEventListener('submit', async (event) => {
    event.preventDefault();
    message('Linking…');
    try {
      const token = document.querySelector('[name="__RequestVerificationToken"]')?.value;
      const response = await fetch('/bff/ownership/links', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', RequestVerificationToken: token },
        body: JSON.stringify({
          campusId: $('link-campus').value, studentId: $('link-student').value,
          userId: $('link-user').value, relationship: $('link-relationship').value
        })
      });
      if (response.status === 404) throw new Error($('link-relationship').value === 'PARENT' ?
      'Not linked. The student must be active and the login email must match a guardian email on the student.' :
      'Not linked. The student must be active and the login must be an active member.');
      if (!response.ok) throw new Error('Link rejected (' + response.status + ').');
      message('Linked. This login can now use the portal for this student.');
    } catch (error) { message(error.message); }
  });
})();
