// Thin page: backend owns tenant checks, transitions, clearance, and persistence.
(() => {
  const $ = (id) => document.getElementById(id);
  const csrf = document.querySelector('input[name="__RequestVerificationToken"]')?.value;
  const uuid = (value) => /^[0-9a-f]{8}-[0-9a-f]{4}-[1-8][0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/i.test(value);
  const campus = () => $('campus')?.value?.trim();
  let clearedEmployee = null,clearanceRevision=0;
  const status = (message) => {$('workflow-status') ? $('workflow-status').textContent = message : void 0;};
  const key = () => crypto.randomUUID();
  async function request(path, method = 'GET', body = null) {
    if (!uuid(campus())) throw Error('Select a campus.');
    const headers = { Accept: 'application/json' };
    if (method !== 'GET') {
      headers.RequestVerificationToken = csrf;
      headers['Content-Type'] = 'application/json';
      headers['Idempotency-Key'] = key();
    }
    const response = await fetch('/bff/workflows/' + path, {
      method, headers, ...(body ? { body: JSON.stringify(body) } : {})
    });
    if (!response.ok) {
      const error = await response.json().catch(() => null);
      throw Error(error?.message || 'Workflow rejected (' + response.status + ').');
    }
    return response.status === 204 ? null : response.json();
  }
  function run(work) {
    status('Submitting request…');
    work().then((result) => status(result || 'Completed.')).catch((error) => status(error.message));
  }
  $('binding-form')?.addEventListener('submit', (event) => {
    event.preventDefault();
    run(async () => {
      const employeeId = $('binding-employee')?.value?.trim();
      const userId = $('binding-user')?.value?.trim();
      if (!uuid(employeeId) || !uuid(userId)) throw Error('Select an employee and a user account.');
      const result = await request('employees/bind-identity', 'POST', { campusId: campus(), employeeId, userId });
      return 'Identity binding: ' + result.status;
    });
  });
  $('clearance-form')?.addEventListener('submit', (event) => {
    event.preventDefault();
    clearedEmployee = null;
    $('exit-button') ? $('exit-button') ? $('exit-button').disabled = true : void 0 : void 0;
    $('clearance-result') ? $('clearance-result') ? $('clearance-result').textContent = '' : void 0 : void 0;
    run(async () => {
      const employeeId = $('exit-employee')?.value?.trim();
      if (!uuid(employeeId)) throw Error('Select an employee.');
      const result = await request('employees/' + employeeId + '/clearance?campusId=' + campus());
      $('clearance-result') ? $('clearance-result') ? $('clearance-result').textContent = result.outstandingAssets + ' outstanding assets.' : void 0 : void 0;
      if (result.outstandingAssets === 0) {
        clearedEmployee = employeeId;
        $('exit-button') ? $('exit-button') ? $('exit-button').disabled = false : void 0 : void 0;
      }
      return result.outstandingAssets === 0 ? 'Clearance passed. Confirm to proceed.' : 'Return all assets first.';
    });
  });
  $('campus')?.addEventListener('input', () => {
    clearedEmployee = null;
    $('exit-button') ? $('exit-button') ? $('exit-button').disabled = true : void 0 : void 0;
    $('clearance-result') ? $('clearance-result') ? $('clearance-result').textContent = '' : void 0 : void 0;
  });
  $('exit-employee')?.addEventListener('input', () => {
    clearedEmployee = null;
    $('exit-button') ? $('exit-button') ? $('exit-button').disabled = true : void 0 : void 0;
  });
  $('exit-button')?.addEventListener('click', () => run(async () => {
    if (!clearedEmployee) throw Error('Run clearance first.');
    if (!confirm('Offboard this employee and revoke linked tenant access?')) return 'Cancelled.';
    const id = clearedEmployee;
    clearedEmployee = null;
    $('exit-button') ? $('exit-button') ? $('exit-button').disabled = true : void 0 : void 0;
    const result = await request('employees/offboard', 'POST', { campusId: campus(), employeeId: id });
    return 'Employee offboarding: ' + result.status;
  }));
  $('purchase-form')?.addEventListener('submit', (event) => {
    event.preventDefault();
    run(async () => {
      const purchaseId = $('purchase-id')?.value?.trim();
      if (!uuid(purchaseId)) throw Error('Select an ordered purchase.');
      const result = await request('procurement/submit-finance', 'POST', { campusId: campus(), purchaseId });
      return 'Finance request: ' + result.status;
    });
  });
  // Pick lists are filled from the owning modules; nobody has to type record IDs.
  const read = async (path) => {
    const response = await fetch(path, { headers: { Accept: 'application/json' } });
    if (!response.ok) throw Error('Unable to load records (' + response.status + ').');
    return response.json();
  };
  const fill = (id, items, label, emptyLabel) => {
    const host = $(id);
    if (!host) return;
    host.replaceChildren();
    for (const item of [{ id: '' }, ...items]) {
      const option = document.createElement('option');
      option.value = item.id;option.textContent = item.id ? label(item) : emptyLabel;host.append(option);
    }
  };
  async function loadRecords() {
    const selected = encodeURIComponent(campus() || '');
    if (!selected) return;
    if ($('binding-employee') || $('exit-employee')) {
      const employees = await read('/hrms/bff/employees?campusId=' + selected);
      const label = (x) => x.givenName + ' ' + x.familyName + ' · ' + x.employeeNumber + ' · ' + x.status;
      fill('binding-employee', employees, label, 'Select employee');
      fill('exit-employee', employees, label, 'Select employee');
    }
    if ($('binding-user'))
    fill('binding-user', await read('/bff/identity/users'), (x) => x.displayName + ' (' + x.email + ')', 'Select user account');
    if ($('purchase-id')) {
      const purchases = (await read('/ams/bff/purchases?campusId=' + selected)).filter((x) => x.status === 'ORDERED');
      fill('purchase-id', purchases, (x) => 'Total ' + x.total + ' · ' + x.id.slice(0, 8), purchases.length ? 'Select purchase' : 'No ordered purchases');
    }
  }
  const load = () => loadRecords().catch((error) => status(error.message));
  $('campus')?.addEventListener('change', load);
  (async () => {
    const campuses = await read('/bff/institution-admin/campuses');
    fill('campus', campuses, (x) => x.name + ' (' + x.code + ')', 'Select campus');
    if (campuses.length && $('campus')) $('campus').value = campuses[0].id;
    await loadRecords();
  })().catch((error) => status(error.message));
})();
