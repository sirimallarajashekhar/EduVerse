# Private tuition, coaching and training centres

`Training` is an institution type next to `School`, `College` and `Mixed`. It covers centres such as abacus,
IIT-JEE coaching and skill training. Apply `database/migrations/025_training_institutions.sql` **before**
deploying this version: enrolment, attendance and marks entry need it for every institution type.

A centre registers at `/register-institution` as "Tuition / coaching / training centre". Operators can also set
`EDUVERSE_BOOTSTRAP_KIND=Training`. Training centres get every subscribed module except Advanced College.

## Setting up a centre

| Centre | Program | Batches | Subjects |
|---|---|---|---|
| Abacus | Abacus | Level 1 – Saturday, Level 2 – Saturday | Abacus |
| IIT-JEE | JEE Main & Advanced | JEE 2027 – Morning, JEE 2027 – Evening | Physics, Chemistry, Mathematics |

The academic year is the centre's session and may last up to three years. Charge fees per enrolment, with
installments if needed, or bill a batch every month (see `FEES_FINANCE.md`).

## What differs from a school

- **Several enrolments.** A student can join several batches or courses in one year. Schools and colleges
  still have one enrolment per student and year, enforced by a unique key.
- **Moving level.** Promoting moves one enrolment, also within the same year. If the student has more than one,
  the administrator chooses which (`enrollmentId` in the lifecycle request).
- **Leaving one course.** Withdrawing with a course chosen ends only that enrolment. Without one, the student
  leaves the centre. A student can rejoin a batch they left.

## For every institution type

- **Attendance** is stored per enrolment.
- **Negative marking.** An assessment has a lowest possible mark, 0 by default. Marks below it are refused.
  A negative percentage is reported as it is, and graded with the band that contains 0%.
- **Ranks.** `GET /api/v1/exams/{examId}/ranks?campusId=...` (administrators) and Exams → View Rank list show the
  overall rank and the rank within the class or batch, by percentage. Equal scores share a rank. Only published
  results are ranked.

## Not included yet

Question banks and online tests, enquiry follow-up, batch seat limits, course
completion certificates, and ranks in the student and parent portals.
