import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { AuthService } from '../core/auth.service';

@Component({
  selector: 'app-forgot-password',
  imports: [FormsModule, RouterLink],
  templateUrl: './forgot-password.html',
  styleUrl: './forgot-password.scss'
})
export class ForgotPassword {
  private auth = inject(AuthService);
  private router = inject(Router);

  step = signal<'email' | 'code' | 'done'>('email');
  email = '';
  code = '';
  newPassword = '';
  confirmPassword = '';
  error = signal('');
  info = signal('');
  busy = signal(false);

  sendCode(): void {
    this.error.set('');
    const email = this.email.trim();
    if (!email) { this.error.set('Email enter karein.'); return; }
    if (!/^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(email)) { this.error.set('Valid email enter karein.'); return; }

    this.busy.set(true);
    this.auth.forgotPassword(email).subscribe({
      next: () => {
        this.busy.set(false);
        this.step.set('code');
        this.info.set('Reset code aapke email par bheja gaya hai.');
      },
      error: () => {
        this.busy.set(false);
        this.error.set('Code bhejne mein masla aaya. Dobara try karein.');
      }
    });
  }

  reset(): void {
    this.error.set('');
    const code = this.code.trim();
    const password = this.newPassword;
    if (!code) { this.error.set('Reset code enter karein.'); return; }
    if (!password || password.length < 6) { this.error.set('Password kam az kam 6 characters ka ho.'); return; }
    if (password !== this.confirmPassword) { this.error.set('Password match nahi kar raha.'); return; }

    this.busy.set(true);
    this.auth.resetPassword(this.email.trim(), code, password).subscribe({
      next: () => {
        this.busy.set(false);
        this.step.set('done');
      },
      error: err => {
        this.busy.set(false);
        this.error.set(err?.error?.message ?? 'Reset fail ho gaya. Code sahi check karein.');
      }
    });
  }

  backToLogin(): void {
    this.router.navigate(['/login']);
  }
}
