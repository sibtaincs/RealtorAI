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
    if (!email) { this.error.set('Enter your email.'); return; }
    if (!/^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(email)) { this.error.set('Enter a valid email.'); return; }

    this.busy.set(true);
    this.auth.forgotPassword(email).subscribe({
      next: () => {
        this.busy.set(false);
        this.step.set('code');
        this.info.set('Reset code was sent to your email.');
      },
      error: () => {
        this.busy.set(false);
        this.error.set('There was a problem sending the code. Please try again.');
      }
    });
  }

  reset(): void {
    this.error.set('');
    const code = this.code.trim();
    const password = this.newPassword;
    if (!code) { this.error.set('Enter the reset code.'); return; }
    if (!password || password.length < 6) { this.error.set('Password must be at least 6 characters.'); return; }
    if (password !== this.confirmPassword) { this.error.set('Passwords do not match.'); return; }

    this.busy.set(true);
    this.auth.resetPassword(this.email.trim(), code, password).subscribe({
      next: () => {
        this.busy.set(false);
        this.step.set('done');
      },
      error: err => {
        this.busy.set(false);
        this.error.set(err?.error?.message ?? 'Reset failed. Please check the code.');
      }
    });
  }

  backToLogin(): void {
    this.router.navigate(['/login']);
  }
}
